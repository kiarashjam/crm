namespace ACI.Application.Common;

public static partial class DomainErrors
{
    /// <summary>
    /// Refusals of what Claude looks up about the club and about what happened: the code is the errorType
    /// Claude's side acts on, spelled as the company's other systems spell it.
    /// </summary>
    public static class AssistantLook
    {
        public static Error UnknownChoice(string what, string asked, IEnumerable<string> known)
        {
            var choices = string.Join(", ", known);
            return new("unknown_choice", $"There is no {what} \"{(asked.Length <= 60 ? asked : asked[..60] + "…")}\". {(choices.Length > 0 ? $"There is: {choices}." : "There is none yet.")}");
        }

        public static Error Invalid(string why) => new("invalid", why);
    }
}
