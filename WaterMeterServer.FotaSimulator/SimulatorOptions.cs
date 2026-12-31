namespace WaterMeterServer.FotaSimulator
{
    public enum SimulationScenario
    {
        Success,
        CrcRetry,
        Resume,
        ReconnectResume,
        DownloadFailure,
        InstallFailure,
        ReadCommand,
        ReadCommandRetry,
        ReadCommandRetryLateResponse,
        MalformedReport,
        HandshakeFailure,
        SequenceFailure,
        DuplicateReport,
        InvalidObject
    }

    public enum FrameFaultMode
    {
        BadCrc,
        BadLength,
        BadTail,
        InvalidPadding
    }

    public enum SequenceFaultMode
    {
        MidGap,
        SessionMismatch,
        FrameRegression
    }

    public sealed class SimulatorOptions
    {
        public string Host { get; private set; } = "127.0.0.1";
        public int Port { get; private set; } = 502;
        public string MeterId { get; private set; } = string.Empty;
        public string AesKey { get; private set; } = string.Empty;
        public int ChunkSize { get; private set; } = 256;
        public int TimeoutSeconds { get; private set; } = 120;
        public SimulationScenario Scenario { get; private set; } = SimulationScenario.Success;
        public ushort CommandObjectId { get; private set; } = 0x70DA;
        public byte[] CommandResponsePayload { get; private set; } = [0x01];
        public bool CommandResponseRejected { get; private set; }
        public int SocketWriteChunkSize { get; private set; }
        public int SocketWriteDelayMilliseconds { get; private set; }
        public FrameFaultMode FaultMode { get; private set; } = FrameFaultMode.BadCrc;
        public SequenceFaultMode SequenceFault { get; private set; } = SequenceFaultMode.MidGap;

        public static SimulatorOptions Create(
            string host,
            int port,
            string meterId,
            string aesKey,
            int chunkSize,
            int timeoutSeconds,
            SimulationScenario scenario,
            ushort commandObjectId = 0x70DA,
            byte[]? commandResponsePayload = null,
            int socketWriteChunkSize = 0,
            int socketWriteDelayMilliseconds = 0,
            FrameFaultMode faultMode = FrameFaultMode.BadCrc,
            SequenceFaultMode sequenceFault = SequenceFaultMode.MidGap,
            bool commandResponseRejected = false)
        {
            var options = new SimulatorOptions
            {
                Host = host,
                Port = port,
                MeterId = meterId,
                AesKey = aesKey,
                ChunkSize = chunkSize,
                TimeoutSeconds = timeoutSeconds,
                Scenario = scenario,
                CommandObjectId = commandObjectId,
                CommandResponsePayload = commandResponsePayload?.ToArray() ?? [0x01],
                CommandResponseRejected = commandResponseRejected,
                SocketWriteChunkSize = socketWriteChunkSize,
                SocketWriteDelayMilliseconds = socketWriteDelayMilliseconds,
                FaultMode = faultMode,
                SequenceFault = sequenceFault
            };

            Validate(options);
            return options;
        }

        public static SimulatorOptions Parse(string[] args)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < args.Length; index++)
            {
                string argument = args[index];
                if (!argument.StartsWith("--", StringComparison.Ordinal))
                {
                    throw new ArgumentException($"Unexpected argument: {argument}");
                }

                if (index + 1 >= args.Length)
                {
                    throw new ArgumentException($"Missing value for {argument}");
                }

                values[argument[2..]] = args[++index];
            }

            var options = new SimulatorOptions
            {
                Host = Get(values, "host") ?? "127.0.0.1",
                Port = ParseInt(Get(values, "port"), 502, "port"),
                MeterId = Get(values, "meter-id") ?? string.Empty,
                AesKey = Get(values, "key") ??
                    Environment.GetEnvironmentVariable("Protocol__AesKey") ??
                    string.Empty,
                ChunkSize = ParseInt(Get(values, "chunk-size"), 256, "chunk-size"),
                TimeoutSeconds = ParseInt(Get(values, "timeout"), 120, "timeout"),
                Scenario = ParseScenario(Get(values, "scenario")),
                CommandObjectId = ParseHexUShort(Get(values, "object-id"), 0x70DA),
                CommandResponsePayload = ParseBase64(Get(values, "response-base64"), [0x01]),
                CommandResponseRejected = ParseBool(Get(values, "read-response-rejected"), false, "read-response-rejected"),
                SocketWriteChunkSize = ParseInt(Get(values, "socket-write-chunk-size"), 0, "socket-write-chunk-size"),
                SocketWriteDelayMilliseconds = ParseInt(Get(values, "socket-write-delay-ms"), 0, "socket-write-delay-ms"),
                FaultMode = ParseFaultMode(Get(values, "fault-mode")),
                SequenceFault = ParseSequenceFault(Get(values, "sequence-fault"))
            };

            Validate(options);
            return options;
        }

        private static void Validate(SimulatorOptions options)
        {
            if (string.IsNullOrWhiteSpace(options.Host))
            {
                throw new ArgumentException("Host is required.", nameof(options.Host));
            }

            if (string.IsNullOrWhiteSpace(options.MeterId) ||
                options.MeterId.Length > 34 ||
                options.MeterId.Length % 2 != 0 ||
                options.MeterId.Any(character => character is < '0' or > '9'))
            {
                throw new ArgumentException(
                    "--meter-id is required and must contain an even number of 2 to 34 decimal digits.");
            }

            if (string.IsNullOrWhiteSpace(options.AesKey))
            {
                throw new ArgumentException(
                    "Set Protocol__AesKey or provide --key with the active AES key in hexadecimal format.");
            }

            if (options.Port is < 1 or > 65535)
            {
                throw new ArgumentOutOfRangeException(nameof(options.Port));
            }

            if (options.ChunkSize is < 1 or > 2048)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(options.ChunkSize),
                    "Chunk size must be between 1 and 2048 bytes.");
            }

            if (options.TimeoutSeconds is < 1 or > 300)
            {
                throw new ArgumentOutOfRangeException(nameof(options.TimeoutSeconds));
            }

            if (options.CommandObjectId == 0)
                throw new ArgumentOutOfRangeException(nameof(options.CommandObjectId));
            if (options.CommandResponseRejected && options.Scenario is not SimulationScenario.ReadCommand and not SimulationScenario.ReadCommandRetry and not SimulationScenario.ReadCommandRetryLateResponse)
                throw new ArgumentException("--read-response-rejected is only valid for the read-command scenario.");
            if (options.CommandResponsePayload.Length is < 1 or > byte.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(options.CommandResponsePayload));
            if (options.SocketWriteChunkSize is < 0 or > 4096)
                throw new ArgumentOutOfRangeException(nameof(options.SocketWriteChunkSize));
            if (options.SocketWriteDelayMilliseconds is < 0 or > 1000)
                throw new ArgumentOutOfRangeException(nameof(options.SocketWriteDelayMilliseconds));
            if (!Enum.IsDefined(options.FaultMode))
                throw new ArgumentOutOfRangeException(nameof(options.FaultMode));
            if (!Enum.IsDefined(options.SequenceFault))
                throw new ArgumentOutOfRangeException(nameof(options.SequenceFault));
        }

        private static string? Get(Dictionary<string, string> values, string key)
        {
            return values.TryGetValue(key, out string? value) ? value : null;
        }

        private static int ParseInt(string? value, int fallback, string name)
        {
            if (value == null)
            {
                return fallback;
            }

            return int.TryParse(value, out int result)
                ? result
                : throw new ArgumentException($"Invalid integer for --{name}: {value}");
        }

        private static bool ParseBool(string? value, bool fallback, string name)
        {
            if (value == null)
                return fallback;
            return bool.TryParse(value, out bool result)
                ? result
                : throw new ArgumentException($"Invalid boolean for --{name}: {value}");
        }

        private static SimulationScenario ParseScenario(string? value)
        {
            return value?.ToLowerInvariant() switch
            {
                null or "success" => SimulationScenario.Success,
                "crc-retry" => SimulationScenario.CrcRetry,
                "resume" => SimulationScenario.Resume,
                "reconnect-resume" => SimulationScenario.ReconnectResume,
                "download-failure" => SimulationScenario.DownloadFailure,
                "install-failure" => SimulationScenario.InstallFailure,
                "read-command" => SimulationScenario.ReadCommand,
                "read-command-retry" => SimulationScenario.ReadCommandRetry,
                "read-command-retry-late-response" => SimulationScenario.ReadCommandRetryLateResponse,
                "malformed-report" => SimulationScenario.MalformedReport,
                "handshake-failure" => SimulationScenario.HandshakeFailure,
                "sequence-failure" => SimulationScenario.SequenceFailure,
                "duplicate-report" => SimulationScenario.DuplicateReport,
                "invalid-object" => SimulationScenario.InvalidObject,
                _ => throw new ArgumentException(
                    "Scenario must be success, crc-retry, resume, reconnect-resume, download-failure, install-failure, read-command, read-command-retry, read-command-retry-late-response, malformed-report, handshake-failure, sequence-failure, duplicate-report, or invalid-object.")
            };
        }

        private static FrameFaultMode ParseFaultMode(string? value)
        {
            return value?.ToLowerInvariant() switch
            {
                null or "crc" => FrameFaultMode.BadCrc,
                "length" => FrameFaultMode.BadLength,
                "tail" => FrameFaultMode.BadTail,
                "padding" => FrameFaultMode.InvalidPadding,
                _ => throw new ArgumentException("Fault mode must be crc, length, tail, or padding.")
            };
        }

        private static SequenceFaultMode ParseSequenceFault(string? value)
        {
            return value?.ToLowerInvariant() switch
            {
                null or "mid" => SequenceFaultMode.MidGap,
                "session" => SequenceFaultMode.SessionMismatch,
                "frame" => SequenceFaultMode.FrameRegression,
                _ => throw new ArgumentException("Sequence fault must be mid, session, or frame.")
            };
        }

        private static ushort ParseHexUShort(string? value, ushort fallback)
        {
            if (value == null) return fallback;
            var text = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? value[2..] : value;
            return ushort.TryParse(text, System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out var result)
                ? result
                : throw new ArgumentException("--object-id must be a hexadecimal 16-bit value.");
        }

        private static byte[] ParseBase64(string? value, byte[] fallback)
        {
            if (value == null) return fallback.ToArray();
            try { return Convert.FromBase64String(value); }
            catch (FormatException ex) { throw new ArgumentException("--response-base64 must be valid Base64.", ex); }
        }
    }
}
