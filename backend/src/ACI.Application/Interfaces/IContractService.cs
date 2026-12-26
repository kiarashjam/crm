using ACI.Application.Common;
using ACI.Application.DTOs;

namespace ACI.Application.Interfaces;

/// <summary>
/// The four automated steps of the contract lifecycle.
/// </summary>
/// <remarks>
/// <list type="number">
/// <item><see cref="CreateDraftAsync"/> — the draft is generated from the
/// organisation's template with the lead's details merged in, ready to read.</item>
/// <item><see cref="UpdateDraftAsync"/> — the CRM user changes whatever they
/// want, while it is still a draft.</item>
/// <item><see cref="SendAsync"/> — one button: mints a signing link, emails the
/// counterparty, freezes the text, and advances the lead's pipeline. The
/// counterparty signs through <see cref="SignByTokenAsync"/>.</item>
/// <item><see cref="CountersignAsync"/> — the CRM user adds their signature,
/// which executes the contract and emails the finished copy to both parties.</item>
/// </list>
/// </remarks>
public interface IContractService
{
    /// <summary>
    /// Records a contract signed outside CadenceE by its signed copy: executed at once, as a
    /// countersignature executes one (the deal won, the member admitted), with the copy kept on
    /// the deal and served as its PDF. Nothing is emailed.
    /// </summary>
    Task<Result<ContractDto>> RecordSignedCopyAsync(
        Guid userId, string? userName, Guid organizationId, RecordSignedCopyRequest request, CancellationToken ct = default);

    Task<Result<ContractDto>> CreateDraftAsync(
        Guid userId, Guid organizationId, CreateContractDraftRequest request, CancellationToken ct = default);

    Task<Result<ContractDto>> GetAsync(
        Guid contractId, Guid userId, Guid organizationId, CancellationToken ct = default);

    /// <summary>The contracts of a lead, without those of a private deal the person may not see.</summary>
    Task<IReadOnlyList<ContractDto>> ListForLeadAsync(
        Guid leadId, Guid userId, Guid organizationId, CancellationToken ct = default);

    /// <summary>
    /// The contracts of a deal the person may see: those drafted on it and those of the lead
    /// it came from. A deal they may not open answers not found.
    /// </summary>
    Task<Result<IReadOnlyList<ContractDto>>> ListForDealAsync(
        Guid dealId, Guid userId, Guid organizationId, CancellationToken ct = default);

    Task<Result<ContractDto>> UpdateDraftAsync(
        Guid contractId, Guid userId, Guid organizationId, UpdateContractRequest request, CancellationToken ct = default);

    /// <summary>
    /// Sends the contract for signature. <c>resend</c> reuses the existing link
    /// rather than minting a second one, which would leave the first live.
    /// </summary>
    Task<Result<SendContractResult>> SendAsync(
        Guid contractId, Guid userId, Guid organizationId, bool resend, CancellationToken ct = default);

    /// <summary>
    /// The counterparty's view of a signing link. Records the first view against
    /// the audit trail.
    /// </summary>
    Task<Result<PublicContractDto>> GetByTokenAsync(
        string rawToken, string? ip, string? userAgent, CancellationToken ct = default);

    /// <summary>The counterparty signs. Notifies the CRM user that it is their turn.</summary>
    Task<Result<PublicContractDto>> SignByTokenAsync(
        string rawToken, SignContractRequest request, string? ip, string? userAgent, CancellationToken ct = default);

    /// <summary>The counterparty declines, which closes the contract.</summary>
    Task<Result<PublicContractDto>> DeclineByTokenAsync(
        string rawToken, DeclineContractRequest request, string? ip, string? userAgent, CancellationToken ct = default);

    /// <summary>
    /// Our signature, which executes the contract and emails the finished copy to
    /// everyone. Only possible once the counterparty has signed.
    /// </summary>
    Task<Result<ContractDto>> CountersignAsync(
        Guid contractId, Guid userId, Guid organizationId, SignContractRequest request, string? ip, CancellationToken ct = default);

    /// <summary>
    /// Re-sends the executed copy. Exists because email delivery is not
    /// guaranteed, and an executed contract nobody received is worth retrying
    /// without signing anything again.
    /// </summary>
    /// <summary>
    /// The contract as a typeset document, for downloading.
    /// </summary>
    /// <remarks>
    /// Available in every state, not only when executed: a CRM user reviewing a draft
    /// wants to see the sheet their counterparty will get, and an unsigned document
    /// is watermarked so it cannot be passed off as an executed one.
    /// </remarks>
    Task<Result<ContractDocument>> GetDocumentAsync(
        Guid contractId, Guid userId, Guid organizationId, CancellationToken ct = default);

    /// <summary>
    /// The same document, for the person holding a signing link.
    /// </summary>
    /// <remarks>
    /// Authorised by the token and nothing else, exactly like the rest of the public
    /// surface, and it returns only the file — no ids, no lead, no audit trail.
    /// </remarks>
    Task<Result<ContractDocument>> GetDocumentByTokenAsync(
        string rawToken, CancellationToken ct = default);

    Task<Result<bool>> ResendExecutedCopyAsync(
        Guid contractId, Guid userId, Guid organizationId, CancellationToken ct = default);

    /// <summary>
    /// Starts Stripe's page for the deposit of the contract behind a signing link, once it is
    /// signed. Authorised by the token alone, like the rest of the signer's surface.
    /// </summary>
    Task<Result<Services.CheckoutStartedDto>> StartDepositCheckoutAsync(string rawToken, CancellationToken ct = default);

    /// <summary>The deposit's invoice with its Swiss QR-bill, for the person holding the signing link, once signed.</summary>
    Task<Result<ContractDocument>> GetDepositQrBillByTokenAsync(string rawToken, string? language, CancellationToken ct = default);

    Task<Result<ContractDto>> VoidAsync(
        Guid contractId, Guid userId, Guid organizationId, string? reason, CancellationToken ct = default);
}
