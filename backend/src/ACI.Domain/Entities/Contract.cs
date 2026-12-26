namespace ACI.Domain.Entities;

/// <summary>
/// Where a contract is in its lifecycle. Stored as a string so the value in the
/// database reads the same as the value in the code and in the API.
/// </summary>
public static class ContractStatuses
{
    public const string Draft = "draft";
    public const string Sent = "sent";
    public const string SignedByClient = "signed_by_client";
    public const string Countersigned = "countersigned";
    public const string Declined = "declined";
    public const string Voided = "voided";
}

/// <summary>
/// A contract sent to a counterparty for signature, and the record of both
/// signatures.
/// </summary>
/// <remarks>
/// <para>
/// The BODY IS STORED, not templated at render time. Once a contract is sent,
/// the exact text the counterparty was shown has to be reproducible years later,
/// and a template rendered on demand would silently change with the template. So
/// the draft is generated from the template ONCE and the resulting text is what
/// gets frozen, signed and archived.
/// </para>
/// <para>
/// The signature itself is a typed name plus the surrounding evidence — when,
/// from what address, with what browser, against which exact body hash. That
/// combination is what a simple electronic signature IS; it is not a qualified
/// signature under ZertES or eIDAS, and the API documentation says so where the
/// distinction could mislead.
/// </para>
/// </remarks>
public class Contract
{
    public Guid Id { get; set; }

    /// <summary>Owning organisation. Every query is scoped by this.</summary>
    public Guid OrganizationId { get; set; }

    /// <summary>The lead this contract belongs to, if it came from one.</summary>
    public Guid? LeadId { get; set; }

    /// <summary>The deal, once the lead has been converted.</summary>
    public Guid? DealId { get; set; }

    /// <summary>
    /// What a deleted private deal left behind: it stays with whoever drafted or sent it and
    /// who may see every deal. As long as there is a deal, the deal says who sees it.
    /// </summary>
    public bool IsPrivate { get; set; }

    public string Status { get; set; } = ContractStatuses.Draft;

    public string Title { get; set; } = string.Empty;

    /// <summary>
    /// The contract text, as Markdown-ish plain text with merge fields already
    /// resolved. Frozen at send time — see the note on this class.
    /// </summary>
    public string Body { get; set; } = string.Empty;

    /// <summary>
    /// SHA-256 of <see cref="Body"/> at the moment of sending, in hex.
    /// </summary>
    /// <remarks>
    /// The point of tamper-evidence: if the stored body were ever altered after
    /// signature, this would no longer match it. Recomputing the hash at read
    /// time instead would defeat the entire purpose.
    /// </remarks>
    public string? BodyHashAtSend { get; set; }

    public string CounterpartyName { get; set; } = string.Empty;
    public string CounterpartyEmail { get; set; } = string.Empty;

    /// <summary>
    /// The club tier this contract admits its counterparty at, when it is a membership
    /// contract; null for any other contract (a private dining agreement, say).
    /// </summary>
    /// <remarks>
    /// Nothing else told a membership contract from the rest: countersigning any contract
    /// admitted whoever had an open application, and one with no application admitted nobody,
    /// so a deal won on a signed membership never made a member. With a tier, countersigning
    /// admits the counterparty through the club's approval at that tier, starting their
    /// application from the lead or the deal's contact when there is none. Frozen with the
    /// body: it can only change while the contract is a draft.
    /// </remarks>
    public string? MembershipTier { get; set; }

    /// <summary>
    /// The deposit the counterparty pays on signing, in <see cref="DepositCurrency"/> (the
    /// club's currency); null when the contract asks for none. Only a membership contract
    /// asks for one, because the deposit goes on the member's account once they are admitted.
    /// </summary>
    /// <remarks>
    /// Frozen at send, like the body: the signer is asked to pay exactly what they were shown.
    /// What was actually paid, and where it went, is kept on the deposit's own row
    /// (ContractDeposit), so a payment arriving never touches this row or its row version.
    /// </remarks>
    public decimal? DepositAmount { get; set; }
    public string? DepositCurrency { get; set; }

    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }

    public DateTime? SentAtUtc { get; set; }
    /// <summary>Set once, after the unopened reminder has been mailed.</summary>
    public DateTime? ReminderSentAtUtc { get; set; }
    public Guid? SentByUserId { get; set; }

    /// <summary>
    /// SHA-256 of the signing token, hex. The raw token is emailed and never
    /// stored, so a database leak does not hand out the ability to sign.
    /// Same treatment the password-reset token already gets.
    /// </summary>
    public string? SigningTokenHash { get; set; }
    public DateTime? SigningTokenExpiresAtUtc { get; set; }

    /// <summary>First time the counterparty opened the link, for the audit trail.</summary>
    public DateTime? FirstViewedAtUtc { get; set; }

    // ── The counterparty's signature ─────────────────────────────────────────
    public string? ClientSignatureName { get; set; }
    public DateTime? ClientSignedAtUtc { get; set; }
    public string? ClientSignatureIp { get; set; }
    public string? ClientSignatureUserAgent { get; set; }

    // ── Ours ─────────────────────────────────────────────────────────────────
    public string? CounterSignatureName { get; set; }
    public DateTime? CounterSignedAtUtc { get; set; }
    public Guid? CounterSignedByUserId { get; set; }
    public string? CounterSignatureIp { get; set; }

    /// <summary>Why it was declined or voided, when it was.</summary>
    public string? ClosedReason { get; set; }

    /// <summary>
    /// When the executed copy was successfully emailed to both parties, or null.
    /// </summary>
    /// <remarks>
    /// Null after a countersignature means the contract is executed but nobody
    /// has been sent it — a state worth being able to see and retry, rather than
    /// assuming delivery because the signature succeeded.
    /// </remarks>
    public DateTime? ExecutedCopySentAtUtc { get; set; }

    /// <summary>
    /// For a contract signed outside CadenceE (on paper, or with another signing service): the
    /// signed copy someone uploaded, kept as an attachment on the deal (or lead). Null for a
    /// contract signed here, whose executed copy is rendered from <see cref="Body"/>.
    /// </summary>
    /// <remarks>
    /// Such a contract is executed by the upload: nobody signs it in CadenceE, nothing is
    /// emailed, and its PDF is the uploaded file itself.
    /// </remarks>
    public Guid? SignedCopyAttachmentId { get; set; }

    /// <summary>
    /// SQL Server's own row stamp, changed by the database on every UPDATE.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The only thing making a state transition atomic. Every gate in
    /// <c>ContractService</c> is a read, a <c>ContractStateMachine.Can</c> check and
    /// a write, with each request holding its own DbContext — so two concurrent
    /// POSTs to the anonymous signing endpoint both read <c>sent</c>, both pass the
    /// check, and both write. The row kept the second signer's name, over the
    /// first's, with two "signed" rows in the audit trail. "Cannot sign twice" was
    /// advice, not a rule.
    /// </para>
    /// <para>
    /// Worse: a sign racing a void reinstated the killed token, because EF's
    /// <c>Update</c> marks every property modified and writes the whole snapshot
    /// back — including the <c>SigningTokenHash</c> the void had just nulled. The
    /// void reported success and silently did nothing.
    /// </para>
    /// <para>
    /// With this, the second writer's save throws <c>DbUpdateConcurrencyException</c>
    /// and the service reloads and re-checks, so it is refused by the state machine
    /// the way it always should have been.
    /// </para>
    /// </remarks>
    public byte[]? RowVersion { get; set; }

    public ICollection<ContractEvent> Events { get; set; } = new List<ContractEvent>();
}

/// <summary>
/// One entry in a contract's audit trail.
/// </summary>
/// <remarks>
/// This is what makes a typed-name signature defensible: not the mark itself but
/// the record of who did what, when, and from where. Append-only by intent —
/// nothing in the application ever updates or deletes a row.
/// </remarks>
public class ContractEvent
{
    public Guid Id { get; set; }
    public Guid ContractId { get; set; }
    public Contract? Contract { get; set; }

    /// <summary>created, edited, sent, viewed, signed, countersigned, emailed, declined, voided.</summary>
    public string Type { get; set; } = string.Empty;

    /// <summary>Human-readable detail, shown in the timeline.</summary>
    public string? Detail { get; set; }

    /// <summary>Null for anything the counterparty did — they have no account.</summary>
    public Guid? ActorUserId { get; set; }

    /// <summary>Free-text actor label, so the counterparty is attributable too.</summary>
    public string? ActorLabel { get; set; }

    public string? Ip { get; set; }
    public string? UserAgent { get; set; }
    public DateTime AtUtc { get; set; }
}
