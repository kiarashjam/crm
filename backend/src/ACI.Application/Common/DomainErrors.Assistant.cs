using System.Globalization;

namespace ACI.Application.Common;

public static partial class DomainErrors
{
    /// <summary>The assistant and what calls to the language model may cost.</summary>
    public static class Ai
    {
        /// <summary>The month's allowance of calls to the model is used up (429, ResultExtensions).</summary>
        public const string MonthlyLimitCode = "Ai.MonthlyLimit";

        /// <summary>The workspace made too many calls in the last minutes (429, ResultExtensions).</summary>
        public const string BusyCode = "Ai.Busy";

        /// <param name="limit">The month's allowance.</param>
        /// <param name="resetsOn">The first day of next month, when it starts again.</param>
        /// <param name="personal">Outside any organization: the allowance is the person's own.</param>
        public static Error MonthlyLimit(int limit, DateOnly resetsOn, bool personal) => new(
            MonthlyLimitCode,
            limit <= 0
                ? (personal
                    ? "The AI is not available outside an organization on this server."
                    : "The AI is turned off in this workspace (its monthly limit is 0). A manager can change that in Settings › Assistant.")
                : (personal
                    ? $"You have used your {limit} AI calls for this month. They start again on {Day(resetsOn)}."
                    : $"This workspace has used its {limit} AI calls for this month. They start again on {Day(resetsOn)}. A manager can raise the limit in Settings › Assistant."));

        public static readonly Error Busy = new(
            BusyCode, "Your team is asking the AI a lot right now. Wait a minute, then try again.");

        private static string Day(DateOnly day) => day.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
    }

    /// <summary>The assistant's chat and settings.</summary>
    public static class Assistant
    {
        /// <summary>No language model is set up on the server (503: ".NotConfigured").</summary>
        public static readonly Error NotConfigured = new(
            "Assistant.NotConfigured", "No language model is set up on this server, so the assistant answers from its built-in rules.");

        /// <summary>The model was asked but did not answer properly (502, ResultExtensions).</summary>
        public static Error ModelFailed(string why) => new("Assistant.ModelFailed", why);

        public static readonly Error QuestionRequired = new("Assistant.QuestionRequired", "Ask a question first.");

        public static readonly Error QuestionTooLong = new("Assistant.QuestionTooLong", "That question is too long. Keep it under 2,000 characters.");

        public static Error LimitInvalid(int max) => new(
            "Assistant.LimitInvalid", $"The monthly limit must be a whole number from 0 to {max.ToString("N0", CultureInfo.InvariantCulture)}, the most this server allows.");

        /// <summary>Someone saved the settings after the version this edit was made from (409).</summary>
        public static readonly Error SettingsChanged = new(
            "AssistantSettings.Changed.Conflict", "Someone changed the assistant's settings since you opened them. Reload to see theirs, then make your change again.");
    }

    /// <summary>
    /// Refusals of the door for Claude (docs/CLAUDE_CONNECTION.md). What follows the prefix is the
    /// errorType Claude's side acts on, spelled as the company's other systems spell it
    /// (ResultExtensions puts it in the answer and gives each its status).
    /// </summary>
    public static class AssistantDoor
    {
        public const string Prefix = "AssistantDoor.";
        public const string InvalidCode = Prefix + "invalid";
        public const string ConnectionEndedCode = Prefix + "connection_ended";
        public const string UnknownChoiceCode = Prefix + "unknown_choice";
        public const string NotFoundCode = Prefix + "not_found";

        public static readonly Error NotOpen = new(Prefix + "not_open", "This workspace is not open to Claude.");
        public static readonly Error Invalid = new(InvalidCode, "This connection could not be made. Start again from Claude.");
        public static readonly Error ConnectionEnded = new(ConnectionEndedCode, "This connection has ended. Connect again from Claude.");
        public static readonly Error ChangesOff = new(Prefix + "changes_off", "Claude can only look things up here.");
        public static readonly Error SignInAgain = new(Prefix + "sign_in_again", "Sign in again first, so we know it is you.");
        public static readonly Error PlatformAdminsOnly = new(Prefix + "platform_admins_only", "Only the people who run CadenceE can open a workspace to Claude.");
        public static readonly Error NotForAssistant = new(Prefix + "not_for_assistant", "Claude cannot use this part of the CRM.");

        /// <summary>One answer for a record that does not exist and one this person may not see.</summary>
        public static readonly Error NoSuchRecord = new(NotFoundCode, "There is no such record, or it is not one you may see.");

        /// <summary>A question that cannot be answered as it was asked, with what to change about it.</summary>
        public static Error Unanswerable(string why) => new(InvalidCode, why);

        /// <summary>A filter that names nothing here, with the first of what there is, so it can be asked again.</summary>
        public static Error UnknownChoice(string what, string asked, IReadOnlyCollection<string> known)
        {
            var some = string.Join(", ", known.Take(30));
            return new(UnknownChoiceCode, $"There is no {what} \"{(asked.Length > 100 ? asked[..100] : asked)}\"."
                + (some.Length == 0 ? "" : $" Choose one of: {some}{(known.Count > 30 ? ", …" : ".")}"));
        }

        public static Error SsoRequired(string workspace) => new(
            Prefix + "sso_required", $"{workspace} asks its team to sign in with Google or Microsoft. Sign in that way, then allow Claude again.");
    }
}
