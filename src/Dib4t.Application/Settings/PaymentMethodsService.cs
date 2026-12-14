using System.Text.Json;
using Dib4t.Application.Common;
using Dib4t.Application.Common.Validation;
using Dib4t.Domain.Settings;
using Microsoft.Extensions.Logging;

namespace Dib4t.Application.Settings;

/// <summary>
/// The payment-method routes of legacy <c>routes/entity.js</c> (T: any signed-in user, as legacy):
/// <c>GET getAllPaymentConditions</c>, <c>POST addPaymentMethod</c>, <c>DELETE deletePaymentMethod/:id</c>.
/// </summary>
public sealed partial class PaymentMethodsService(IPaymentMethodRepository methods, ILogger<PaymentMethodsService> logger)
{
    public Task<IReadOnlyList<PaymentMethod>> ListAsync(CancellationToken cancellationToken) => methods.ListAsync(cancellationToken);

    /// <summary>Joi (400) → name taken (400 <see cref="SettingsMessages.PaymentMethodTaken"/>) → insert.</summary>
    public async Task<Result<PaymentMethod>> AddAsync(JsonElement body, CancellationToken cancellationToken)
    {
        var validated = SettingsValidators.ValidatePaymentMethod(body);
        if (!validated.IsSuccess)
        {
            return validated.Error;
        }

        if (await methods.ExistsAsync(validated.Value, cancellationToken))
        {
            return Error.Validation(SettingsMessages.PaymentMethodTaken);
        }

        var method = await methods.InsertAsync(validated.Value, cancellationToken);
        LogAdded(method.Id, method.Name);
        return method;
    }

    /// <summary>
    /// New-app rename (<c>PUT updatePaymentMethod/:id</c>), checked like add and delete: id cast (500) → Joi (400) →
    /// unknown (400 <see cref="SettingsMessages.PaymentMethodMissing"/>) → same name (answers it unchanged) → name
    /// taken (400 <see cref="SettingsMessages.PaymentMethodTaken"/>) → rename. Budgets keep the name they were made
    /// with (they store the text, not the id).
    /// </summary>
    public async Task<Result<PaymentMethod>> RenameAsync(string id, JsonElement body, CancellationToken cancellationToken)
    {
        if (LegacyObjectId.Cast(id) is not { } objectId)
        {
            return Error.Failure(LegacyMessages.SomethingFailed);
        }

        var validated = SettingsValidators.ValidatePaymentMethod(body);
        if (!validated.IsSuccess)
        {
            return validated.Error;
        }

        var method = await methods.FindByIdAsync(objectId, cancellationToken);
        if (method is null)
        {
            return Error.Validation(SettingsMessages.PaymentMethodMissing);
        }

        if (method.Name == validated.Value)
        {
            return method;
        }

        if (await methods.ExistsAsync(validated.Value, cancellationToken))
        {
            return Error.Validation(SettingsMessages.PaymentMethodTaken);
        }

        if (await methods.RenameAsync(objectId, validated.Value, cancellationToken) is not { } renamed)
        {
            return Error.Validation(SettingsMessages.PaymentMethodMissing);
        }

        LogRenamed(renamed.Id, method.Name, renamed.Name);
        return renamed;
    }

    /// <summary>
    /// id cast (500) → unknown (400 <see cref="SettingsMessages.PaymentMethodMissing"/>, legacy status) → delete →
    /// nothing deleted (500 <see cref="LegacyMessages.ServerError"/>) → answers the deleted method.
    /// </summary>
    public async Task<Result<PaymentMethod>> DeleteAsync(string id, CancellationToken cancellationToken)
    {
        if (LegacyObjectId.Cast(id) is not { } objectId)
        {
            return Error.Failure(LegacyMessages.SomethingFailed);
        }

        var method = await methods.FindByIdAsync(objectId, cancellationToken);
        if (method is null)
        {
            return Error.Validation(SettingsMessages.PaymentMethodMissing);
        }

        if (await methods.DeleteAsync(objectId, cancellationToken) is null)
        {
            return Error.Failure(LegacyMessages.ServerError);
        }

        LogDeleted(method.Id, method.Name);
        return method;
    }

    [LoggerMessage(EventId = 40, Level = LogLevel.Information, Message = "Payment method {PaymentMethodId} added: {Name}")]
    private partial void LogAdded(string paymentMethodId, string? name);

    [LoggerMessage(EventId = 41, Level = LogLevel.Information, Message = "Payment method {PaymentMethodId} deleted: {Name}")]
    private partial void LogDeleted(string paymentMethodId, string? name);

    [LoggerMessage(EventId = 42, Level = LogLevel.Information, Message = "Payment method {PaymentMethodId} renamed: {OldName} → {Name}")]
    private partial void LogRenamed(string paymentMethodId, string? oldName, string? name);
}
