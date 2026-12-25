namespace ACI.Application.Common;

public static partial class DomainErrors
{
    /// <summary>
    /// Refusals of what Claude looks up (AssistantFindController): the errorType Claude's side acts
    /// on, spelled as the company's other systems spell it, and a sentence it can pass on.
    /// </summary>
    public static class AssistantFind
    {
        /// <summary>One answer for a record that does not exist and one this person may not see.</summary>
        public static readonly Error NotFound = new("not_found", "There is no such record, or it is not one you may see.");

        /// <summary>A filter naming something this workspace does not have is refused, never ignored.</summary>
        public static Error UnknownChoice(string what, string asked, IEnumerable<string> known) =>
            new("unknown_choice", $"There is no {what} \"{LookText.Clip(asked, 100)}\". There are: {string.Join(", ", known)}.");

        public static Error Invalid(string why) => new("invalid", why);
    }
}
