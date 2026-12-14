namespace WaterMeterServer.Domain.Models;

public sealed record ApiSessionIdentity(ApiCredentialScope CredentialScope, bool MustChangePassword);
