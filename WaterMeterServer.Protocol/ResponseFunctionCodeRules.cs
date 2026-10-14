using WaterMeterServer.Domain.Constants;

namespace WaterMeterServer.Protocol;

public static class ResponseFunctionCodeRules
{
    public static bool IsExpectedResponse(byte requestFunctionCode, byte responseFunctionCode) =>
        requestFunctionCode switch
        {
            ProtocolConstants.FunCodeReadData => responseFunctionCode == ProtocolConstants.FunCodeResponseReadData,
            ProtocolConstants.FunCodeWriteData => responseFunctionCode == ProtocolConstants.FunCodeResponseWriteData,
            ProtocolConstants.FunCodeReadRecordsByTime => responseFunctionCode is
                ProtocolConstants.FunCodeResponseReadRecordsByTime or ProtocolConstants.FunCodeNegativeReadRecordsByTime,
            ProtocolConstants.FunCodeReadRecentRecords => responseFunctionCode is
                ProtocolConstants.FunCodeResponseReadRecentRecords or ProtocolConstants.FunCodeNegativeReadRecentRecords,
            _ => false
        };
}
