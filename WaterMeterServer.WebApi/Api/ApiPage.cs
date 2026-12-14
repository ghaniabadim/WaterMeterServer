namespace WaterMeterServer.WebApi;

public sealed record ApiPage<T>(IReadOnlyList<T> Items, int Total, int Limit, int Offset);
