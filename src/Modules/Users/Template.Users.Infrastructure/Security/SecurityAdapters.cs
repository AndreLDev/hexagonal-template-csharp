using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Template.Users.Application;
using Template.Users.Domain;

namespace Template.Users.Infrastructure.Security;

/// <summary>
/// PBKDF2-SHA256 (nativo do .NET, sem dependência). O formato guarda o algoritmo e as
/// iterações, então dá para aumentar o custo ou trocar de algoritmo sem invalidar senhas antigas.
/// Formato: <c>pbkdf2-sha256$iterações$salt$hash</c>.
/// </summary>
internal sealed class Pbkdf2PasswordHasher(int iterations) : IPasswordHasher
{
    private const string Algorithm = "pbkdf2-sha256";
    private const int SaltSize = 16;
    private const int HashSize = 32;

    public PasswordHash Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, HashSize);
        return new PasswordHash($"{Algorithm}${iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}");
    }

    public bool Verify(string password, PasswordHash stored)
    {
        var parts = stored.Value.Split('$');
        if (parts.Length != 4 || parts[0] != Algorithm || !int.TryParse(parts[1], CultureInfo.InvariantCulture, out var storedIterations))
            return false;

        try
        {
            var salt = Convert.FromBase64String(parts[2]);
            var expected = Convert.FromBase64String(parts[3]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, storedIterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}

internal sealed class SecureTokenGenerator : ISecureTokenGenerator
{
    public string Generate() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
}

/// <summary>
/// Adapter de desenvolvimento: "envia" o e-mail escrevendo no log. Troque por SMTP/SES.
/// O corpo traz códigos de verificação e de troca de senha: só vai para o log com
/// <paramref name="logBody"/> ligado (desenvolvimento). Em produção, quem lê os logs não pode tomar uma conta.
/// </summary>
internal sealed class LoggingEmailSender(ILogger<LoggingEmailSender> logger, bool logBody) : IEmailSender
{
    public Task SendAsync(EmailMessage message, CancellationToken ct)
    {
        if (logBody)
            logger.LogInformation("E-mail (desenvolvimento) para {To} | {Subject} | {Body}", message.To, message.Subject, message.Body);
        else
            logger.LogInformation("E-mail não enviado para {To} | {Subject}: configure um provedor de e-mail", message.To, message.Subject);
        return Task.CompletedTask;
    }
}
