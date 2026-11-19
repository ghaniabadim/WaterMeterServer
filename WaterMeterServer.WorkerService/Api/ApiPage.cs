namespace WorkerService.Api;

public sealed record ApiPage<T>(IReadOnlyList<T> Items, int Total, int Limit, int Offset);
