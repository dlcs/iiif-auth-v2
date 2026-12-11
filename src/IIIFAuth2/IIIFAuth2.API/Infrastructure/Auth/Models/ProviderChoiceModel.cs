namespace IIIFAuth2.API.Infrastructure.Auth.Models;

/// <summary>
/// View model for rendering the ProviderChoice view, the steps of access services with several role providers, every
/// one of which the user must complete
/// </summary>
/// <param name="Title">Title of page</param>
/// <param name="Options">A step per provider</param>
public record ProviderChoiceModel(string Title, IReadOnlyList<ProviderChoiceOption> Options);

/// <param name="Label">Text of link, e.g. "Sign in"</param>
/// <param name="Uri">Access service uri, with provider and origin</param>
/// <param name="Done">Whether the user's session already has this provider's roles or appointments</param>
/// <param name="Terms">For a clickthrough step, paragraphs of the terms accepted by completing it</param>
public record ProviderChoiceOption(string Label, Uri Uri, bool Done = false, IReadOnlyList<string>? Terms = null);
