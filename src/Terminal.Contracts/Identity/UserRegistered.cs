namespace Terminal.Contracts.Identity;

public sealed record UserRegistered(Guid UserId, DateTimeOffset RegisteredAt);

/// <summary>Raised in process by the identity module once a new user is stored; other modules provision from it.</summary>
public interface IUserRegisteredHandler
{
    Task HandleAsync(UserRegistered registered, CancellationToken cancellationToken);
}
