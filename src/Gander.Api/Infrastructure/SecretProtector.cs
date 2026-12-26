using Microsoft.AspNetCore.DataProtection;

namespace Gander.Api.Infrastructure;

/// <summary>Encrypts credentials before they are written to the database.</summary>
public class SecretProtector(IDataProtectionProvider provider)
{
    private readonly IDataProtector _protector = provider.CreateProtector("Gander.Secrets.v1");

    public string Protect(string value) => _protector.Protect(value);
    public string Unprotect(string value) => _protector.Unprotect(value);
}
