namespace IIIFAuth2.API.Infrastructure.Auth.Models;

/// <summary>
/// View model for rendering the ProviderChoice view, offered by access services with several role providers
/// </summary>
/// <param name="Title">Title of page</param>
/// <param name="Options">A link per provider</param>
public record ProviderChoiceModel(string Title, IReadOnlyList<ProviderChoiceOption> Options);

/// <param name="Label">Text of link, e.g. "Sign in"</param>
/// <param name="Uri">Access service uri, with provider and origin</param>
public record ProviderChoiceOption(string Label, Uri Uri);
