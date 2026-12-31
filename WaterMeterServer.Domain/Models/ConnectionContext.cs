using System.IO.Pipelines;
using System.Net;
using System.Threading;
using WaterMeterServer.Domain.Entities;

namespace WaterMeterServer.Domain.Models
{
    public class ConnectionContext
    {
        public enum TransportState
        {
            WaitForReporting,
            ReportingComplete,
            SendingCommand,
            FirmwareUpgrading,
            EndConnection
        }

        public string ConnectionId { get; } = Guid.NewGuid().ToString();
        public IPEndPoint? RemoteEndPoint { get; set; }
        public string? MeterId { get; set; }
        public uint? SessionId { get; set; }
        public CancellationTokenSource? ConnectionCancellation { get; set; }

        public TransportState CurrentState { get; set; } = TransportState.WaitForReporting;

        public PipeReader Reader { get; set; } = null!;
        public PipeWriter Writer { get; set; } = null!;

        public DateTime LastActivity { get; set; } = DateTime.UtcNow;
        public Device Device { get; set; } = null!;
        public ushort SequenceNumber { get; set; }
        public ushort ServerFrameNumber { get; private set; }
        public byte? LastTerminalMid { get; private set; }
        public ushort? LastTerminalFrameNumber { get; private set; }
        public byte[]? LastResponse { get; set; }
        public List<long> PreparedCommandAttemptIds { get; } = new();
        public bool PreparedCommandsFlushed { get; set; }
        public DateTime? ReadCommandRetryAtUtc { get; set; }
        public int ReadCommandAttemptsOnConnection { get; set; }
        public bool FirmwareUpgradeStartedOnConnection { get; set; }
        private readonly HashSet<string> _acceptedPeriodicReportKeys = new(StringComparer.Ordinal);

        public bool HasAcceptedPeriodicReport(string reportKey) => _acceptedPeriodicReportKeys.Contains(reportKey);
        public void MarkPeriodicReportAccepted(string reportKey) => _acceptedPeriodicReportKeys.Add(reportKey);

        public void RollbackTerminalFrame(byte mid, ushort frameNumber, byte? previousMid, ushort? previousFrameNumber)
        {
            if (LastTerminalMid == mid && LastTerminalFrameNumber == frameNumber)
            {
                LastTerminalMid = previousMid;
                LastTerminalFrameNumber = previousFrameNumber;
            }
        }

        public TerminalFrameDisposition AcceptTerminalFrame(byte mid, ushort frameNumber)
        {
            if (LastTerminalMid == mid &&
                LastTerminalFrameNumber == frameNumber)
            {
                return TerminalFrameDisposition.Duplicate;
            }

            if (LastTerminalMid.HasValue && mid != unchecked((byte)(LastTerminalMid.Value + 1)))
            {
                return TerminalFrameDisposition.Invalid;
            }

            if (LastTerminalFrameNumber.HasValue &&
                frameNumber <= LastTerminalFrameNumber.Value)
            {
                return TerminalFrameDisposition.Invalid;
            }

            LastTerminalMid = mid;
            LastTerminalFrameNumber = frameNumber;
            return TerminalFrameDisposition.New;
        }

        public void ResetForNewSession(uint sessionId)
        {
            SessionId = sessionId;
            CurrentState = TransportState.WaitForReporting;
            SequenceNumber = 0;
            ServerFrameNumber = 0;
            LastTerminalMid = null;
            LastTerminalFrameNumber = null;
            LastResponse = null;
            _acceptedPeriodicReportKeys.Clear();
            PreparedCommandAttemptIds.Clear();
            PreparedCommandsFlushed = false;
            ReadCommandRetryAtUtc = null;
            ReadCommandAttemptsOnConnection = 0;
            FirmwareUpgradeStartedOnConnection = false;
        }

        public ushort NextServerFrameNumber()
        {
            if (ServerFrameNumber == ushort.MaxValue)
            {
                throw new InvalidOperationException("Server frame number exhausted; a new session handshake is required.");
            }

            return ++ServerFrameNumber;
        }
    }

    public enum TerminalFrameDisposition
    {
        New,
        Duplicate,
        Invalid
    }
}
