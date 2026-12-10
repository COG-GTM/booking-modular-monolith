namespace Identity.Configurations;

public class AuthOptions
{
    public string IssuerUri { get; set; }
    public string? SigningKeyPath { get; set; }
    public string? DataProtectionKeysPath { get; set; }
    public string? DataProtectionApplicationName { get; set; }
}
