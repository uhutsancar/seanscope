using System.Data.Common;
using Microsoft.Extensions.Logging;
using Terminal.Contracts.Identity;

namespace Terminal.Modules.Identity;

/// <summary>
/// Tells the other modules a user now exists. A handler failing on the database does not undo the registration:
/// every handler also provisions lazily on first use, so the failure is logged and the sign-up still succeeds.
/// </summary>
internal sealed partial class RegistrationEvents(IEnumerable<IUserRegisteredHandler> handlers, ILogger<RegistrationEvents> logger)
{
    public async Task PublishAsync(UserRegistered registered, CancellationToken cancellationToken)
    {
        foreach (var handler in handlers)
        {
            try
            {
                await handler.HandleAsync(registered, cancellationToken);
            }
            catch (DbException exception)
            {
                LogHandlerFailed(logger, handler.GetType().Name, registered.UserId, exception);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Handler} could not provision user {UserId}; it will provision on first use")]
    private static partial void LogHandlerFailed(ILogger logger, string handler, Guid userId, Exception exception);
}
