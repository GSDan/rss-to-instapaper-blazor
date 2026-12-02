using Microsoft.AspNetCore.Components.Forms;
using RssToInstapaper.Client.Http;

namespace RssToInstapaper.Client.Forms;

/// <summary>
/// Shows server-side validation errors (<c>ValidationProblemDetails</c>, camelCase request fields) next to the
/// matching form inputs. Errors for fields without an input come back as general messages for an alert.
/// A field's server error disappears as soon as the user edits that field.
/// </summary>
public sealed class ServerValidation
{
    private readonly EditContext _editContext;
    private readonly ValidationMessageStore _store;
    private readonly IReadOnlyDictionary<string, string> _serverFieldToProperty;

    /// <param name="serverFieldToProperty">Server error key (e.g. <c>newPassword</c>) → model property name.</param>
    public ServerValidation(EditContext editContext, IReadOnlyDictionary<string, string> serverFieldToProperty)
    {
        _editContext = editContext;
        _store = new ValidationMessageStore(editContext);
        _serverFieldToProperty = new Dictionary<string, string>(serverFieldToProperty, StringComparer.OrdinalIgnoreCase);
        editContext.OnFieldChanged += (_, e) => _store.Clear(e.FieldIdentifier);
    }

    /// <summary>Applies the problem's field errors; returns the messages that don't belong to any input.</summary>
    public IReadOnlyList<string> Apply(ApiProblem problem)
    {
        _store.Clear();
        var general = new List<string>();

        if (problem.Errors.Count == 0)
        {
            general.Add(problem.Detail ?? problem.Title ?? "Something went wrong. Please try again.");
        }

        foreach (var (serverField, messages) in problem.Errors)
        {
            if (_serverFieldToProperty.TryGetValue(serverField, out var property))
            {
                _store.Add(_editContext.Field(property), messages);
            }
            else
            {
                general.AddRange(messages);
            }
        }

        _editContext.NotifyValidationStateChanged();
        return general;
    }

    public void Clear()
    {
        _store.Clear();
        _editContext.NotifyValidationStateChanged();
    }
}
