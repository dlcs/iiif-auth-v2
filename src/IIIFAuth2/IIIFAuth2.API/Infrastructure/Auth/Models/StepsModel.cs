namespace IIIFAuth2.API.Infrastructure.Auth.Models;

/// <summary>
/// View model for rendering the Steps view, the steps of access services with several role providers, every
/// one of which the user must complete
/// </summary>
/// <param name="Title">Title of page</param>
/// <param name="Steps">A step per provider</param>
public record StepsModel(string Title, IReadOnlyList<StepModel> Steps);

/// <param name="Label">Text of link, e.g. "Sign in"</param>
/// <param name="Uri">Access service uri, with provider and origin</param>
/// <param name="Done">Whether the user's session already has this provider's roles or appointments</param>
/// <param name="Terms">For a clickthrough step, the terms accepted by completing it, as sanitised HTML</param>
public record StepModel(string Label, Uri Uri, bool Done = false, IReadOnlyList<string>? Terms = null);
