using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Terminal.Modules.Identity;

// Login hashes a password even when the e-mail is unknown, so response time does not reveal which accounts exist.
internal sealed class DummyPasswordCheck
{
    private readonly PasswordHasher<TerminalUser> hasher;
    private readonly TerminalUser user = new();
    private readonly string hash;

    public DummyPasswordCheck(IOptions<PasswordHasherOptions> options)
    {
        hasher = new PasswordHasher<TerminalUser>(options);
        hash = hasher.HashPassword(user, Guid.NewGuid().ToString("N"));
    }

    public void Run(string password) => _ = hasher.VerifyHashedPassword(user, hash, password);
}
