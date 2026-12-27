namespace HomeManagement.Infrastructure.Api;

public static class CertificateAuthorityEndpoint
{
    /// <summary>
    /// The public certificate of the home's certificate authority, which a phone or PC installs once to trust HTTPS of the hub.
    /// </summary>
    /// <remarks>
    /// Without a sign-in: a new device needs it before it can open the hub, and it holds no secret.
    /// </remarks>
    public static void MapCertificateAuthority(this WebApplication app)
    {
        // Set by install.sh; a hub run by hand has no certificate authority.
        if (app.Configuration["CertificateAuthorityPath"] is not { Length: > 0 } path)
        {
            return;
        }

        // iOS offers to install a certificate only with this content type.
        app.MapGet("/home-management-ca.crt", () => Results.File(path, "application/x-x509-ca-cert"))
            .AllowAnonymous();
    }
}
