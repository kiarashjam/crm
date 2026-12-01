using System.Globalization;
using ACI.Application.Common.I18n;

namespace ACI.Application.Common;

/// <summary>A composed message: subject, plain-text part, HTML part.</summary>
public record EmailContent(string Subject, string Text, string Html);

/// <summary>
/// The wording of the contract emails, drawn in the one email design (<see cref="EmailLayout"/>).
/// </summary>
/// <remarks>
/// <para>
/// Pulled out of <c>SmtpEmailSender</c> deliberately. While these lived as private
/// string concatenation inside the sender there was no way to assert anything about
/// them without opening an SMTP connection — which is why, in most codebases,
/// email content is the least tested thing that customers actually read. Out here
/// they are pure functions of their arguments, so the escaping, the links and the
/// full contract text are all checkable, and the HTML can be rendered and looked at.
/// </para>
/// <para>
/// What goes to the counterparty (the request to sign, its reminder, the executed copy) wears
/// the club's look, under the workspace's name: it is the workspace's contract, not the
/// software's. The note that the counterparty has signed goes to the team, in CadenceE's own.
/// Each message carries BOTH parts — a text-only client still gets the whole contract, not a
/// "please enable HTML" stub.
/// </para>
/// <para>
/// What goes to the counterparty is written in their language (en, de or fr, with the words in
/// <see cref="MemberTexts"/>, as the club's other emails are); the caller works it out
/// (IContractRepository.LanguageOfAsync). Without one it is English, as it always was. The
/// contract's own text and its signature record are not translated: they are the evidence.
/// </para>
/// </remarks>
public static class ContractEmailContent
{
    private static string T(string language, string key, params (string, object?)[] args) => MemberTexts.T(language, key, args);

    /// <summary>One of ours, else English: what these emails were written in before they had a language.</summary>
    private static string Language(string? language) => AppLanguages.Normalise(language) ?? AppLanguages.English;

    private static string Hi(string? recipientName) => Hi(AppLanguages.English, recipientName);

    private static string Hi(string language, string? recipientName)
        => string.IsNullOrWhiteSpace(recipientName) ? T(language, "contract.hiNoName") : T(language, "contract.hi", ("name", recipientName.Trim()));

    private static EmailDesign Counterparty(string organizationName, string senderName, string language) =>
        new(EmailLook.Club, organizationName)
        {
            Language = language,
            FooterNote = string.IsNullOrWhiteSpace(organizationName)
                ? T(language, "contract.sentBy", ("sender", senderName))
                : T(language, "contract.sentByFor", ("sender", senderName), ("club", organizationName.Trim())),
        };

    /// <summary>A day with the month in the reader's language (English keeps the invariant names it always printed).</summary>
    private static string Day(DateTime utc, string language) => utc.ToString(T(language, "contract.day"), MemberTexts.Culture(language, null));

    /// <summary>Step 3: the counterparty is asked to read and sign.</summary>
    /// <param name="hasAttachment">
    /// Whether the unsigned copy travels with the message. Said out loud, because an
    /// attachment nobody mentions is an attachment nobody opens — and a recipient
    /// who has been told to expect one will notice if a relay strips it.
    /// </param>
    /// <param name="language">The counterparty's language: en, de or fr; anything else is English.</param>
    public static EmailContent ForSignature(
        string senderName, string recipientName, string organizationName,
        string contractTitle, string signUrl, bool hasAttachment = false, string? language = null)
    {
        var l = Language(language);
        var (club, title) = (("club", (object?)organizationName), ("title", (object?)contractTitle));
        var subject = T(l, "contract.signSubject", club, title);
        var design = Counterparty(organizationName, senderName, l);
        design.Eyebrow = T(l, "contract.signEyebrow");
        design.Title = T(l, "contract.signTitle");
        design.Preheader = T(l, "contract.signPreheader", club, title);
        design
            .Paragraph(Hi(l, recipientName))
            .Paragraph(T(l, "contract.signLead", club))
            .Facts([
                (T(l, "contract.factContract"), contractTitle),
                (T(l, "contract.factFrom"), organizationName),
                (T(l, "contract.factAttached"), hasAttachment ? T(l, "contract.unsignedCopy") : null),
            ])
            .Paragraph(hasAttachment ? T(l, "contract.copyAttached") : null)
            .Button(T(l, "contract.signButton"), signUrl)
            .Note(T(l, "contract.signNote", ("days", ContractSigningToken.Lifetime.TotalDays.ToString("0", CultureInfo.InvariantCulture))))
            .SignOff(T(l, "signOff"), organizationName);
        return EmailLayout.Compose(design, subject);
    }

    /// <summary>
    /// The one reminder to a counterparty who has not opened a contract three days after it was
    /// sent (ContractReminderBackgroundService). Only the signing link's hash is kept, so it
    /// points back to the original email rather than carrying a link.
    /// </summary>
    /// <param name="sentAtUtc">When the contract was sent.</param>
    /// <param name="linkExpiresAtUtc">When the link in the original email stops working.</param>
    /// <param name="language">The counterparty's language: en, de or fr; anything else is English.</param>
    public static EmailContent Reminder(
        string senderName, string recipientName, string organizationName, string contractTitle,
        DateTime? sentAtUtc = null, DateTime? linkExpiresAtUtc = null, string? language = null)
    {
        var l = Language(language);
        var title = ("title", (object?)contractTitle);
        var design = Counterparty(organizationName, senderName, l);
        design.Eyebrow = T(l, "contract.reminderEyebrow");
        design.Title = T(l, "contract.reminderTitle");
        design.Preheader = T(l, "contract.reminderPreheader", title);
        design
            .Paragraph(Hi(l, recipientName))
            .Paragraph(T(l, "contract.reminderLead"))
            .Facts([
                (T(l, "contract.factContract"), contractTitle),
                (T(l, "contract.factFrom"), string.IsNullOrWhiteSpace(organizationName) ? null : organizationName),
                (T(l, "contract.factSentOn"), sentAtUtc is { } sent ? Day(sent, l) : null),
                (T(l, "contract.factLinkUntil"), linkExpiresAtUtc is { } expires ? Day(expires, l) : null),
            ])
            .Paragraph(T(l, "contract.notAgreed"), muted: true)
            .SignOff(T(l, "signOff"), organizationName);
        return EmailLayout.Compose(design, T(l, "contract.reminderSubject", title));
    }

    /// <summary>Step 3 done: we are told to countersign.</summary>
    public static EmailContent SignedNotification(
        string senderName, string recipientName, string counterpartyName,
        string contractTitle, string contractUrl)
    {
        var subject = $"{counterpartyName} signed “{contractTitle}” — your signature is next";
        var who = string.IsNullOrWhiteSpace(counterpartyName) ? null : counterpartyName.Trim();
        var design = new EmailDesign(EmailLook.Product)
            {
                Language = "en",
                Eyebrow = "Contract signed",
                Title = who == null ? "They have signed" : $"{who} has signed",
                Preheader = $"“{contractTitle}” is signed on their side. Your countersignature is next.",
                FooterNote = "You received this because a contract you created was signed.",
            }
            .Paragraph(Hi(recipientName))
            .Note($"{who ?? "The counterparty"} has signed “{contractTitle}”.", EmailTone.Success)
            .Paragraph("Add your countersignature to execute it and send the finished copy to everyone.")
            .Button("Countersign the contract", contractUrl);
        return EmailLayout.Compose(design, subject);
    }

    /// <summary>
    /// Step 4: the executed contract, to both parties.
    /// </summary>
    /// <remarks>
    /// The full text travels INLINE as well as in any attachment: inline text is readable in
    /// every client, quotable in a reply, and printable — and it is the same string whose hash
    /// was stamped at send time, so it is the evidence rather than a rendering of it. The
    /// signature record, with both names, both times and that hash, follows it under a note in
    /// the success colours that says what it is.
    /// </remarks>
    /// <param name="hasAttachment">
    /// Whether the typeset copy travels with the message. The text stays in the body
    /// either way: an inline copy survives a stripped attachment, an archive-to-text
    /// rule, and a reply that quotes it.
    /// </param>
    /// <param name="language">The reader's language: en, de or fr; anything else is English.</param>
    public static EmailContent Executed(
        string senderName, string recipientName, string organizationName,
        string contractTitle, string contractBody, string signatureBlock,
        bool hasAttachment = false, string? language = null)
    {
        var l = Language(language);
        var title = ("title", (object?)contractTitle);
        var subject = T(l, "contract.executedSubject", title);
        var design = Counterparty(organizationName, senderName, l);
        design.Eyebrow = T(l, "contract.executedEyebrow");
        design.Title = T(l, "contract.executedTitle");
        design.Preheader = T(l, "contract.executedPreheader", title);
        design
            .Paragraph(Hi(l, recipientName))
            .Paragraph(T(l, "contract.executedLead", title))
            .Paragraph(T(l, hasAttachment ? "contract.executedAttached" : "contract.executedInline"))
            .Heading(contractTitle)
            .Preformatted(contractBody)
            .Note(T(l, "contract.executedNote"), EmailTone.Success)
            // Set out as written, as the contract is: its columns line up, and the 64-character
            // hash wraps on a phone where a note's text would push the email off the screen.
            .Preformatted(signatureBlock)
            .SignOff(T(l, "signOff"), organizationName);
        return EmailLayout.Compose(design, subject);
    }
}
