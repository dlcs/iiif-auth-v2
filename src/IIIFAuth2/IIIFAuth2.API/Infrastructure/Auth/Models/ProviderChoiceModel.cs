namespace IIIFAuth2.API.Infrastructure.Auth.Models;

/// <summary>
/// View model for rendering the ProviderChoice view, offered by access services with several role providers
/// </summary>
/// <param name="Title">Title of page</param>
/// <param name="Options">A link per provider</param>
/// <param name="RequireAll">If true every option is a step the user must complete, else the user picks one</param>
public record ProviderChoiceModel(string Title, IReadOnlyList<ProviderChoiceOption> Options, bool RequireAll = false);

/// <param name="Label">Text of link, e.g. "Sign in"</param>
/// <param name="Uri">Access service uri, with provider and origin</param>
/// <param name="Done">For steps, whether the user's session already has this provider's roles or appointments</param>
public record ProviderChoiceOption(string Label, Uri Uri, bool Done = false);
