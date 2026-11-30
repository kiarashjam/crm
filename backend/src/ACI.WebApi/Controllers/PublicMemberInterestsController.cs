using ACI.Application.Common;
using ACI.Application.DTOs;
using ACI.Application.Services;
using ACI.WebApi.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ACI.WebApi.Controllers;

/// <summary>
/// Where the club's own website asks for the interests its members choose from, and posts what
/// one member chose: anonymous, and proven by its signature with the workspace's onboarding
/// secret (X-Cadence-Timestamp and X-Cadence-Signature-256), as its meeting reports are.
/// </summary>
/// <remarks>
/// Both are POSTs because the signature is over the body, which names the workspace. The
/// contract is in backend/README.md (Member interests from the club's website).
/// </remarks>
[ApiController]
[AllowAnonymous]
[Route("api/public/member-interests")]
[Produces("application/json")]
public class PublicMemberInterestsController : ControllerBase
{
    private readonly IMemberInterestsService _interests;
    public PublicMemberInterestsController(IMemberInterestsService interests) => _interests = interests;

    /// <summary>The member interests catalogue in its families; with a member named, what they have chosen.</summary>
    /// <response code="200">The catalogue (empty lists when the club has none).</response>
    /// <response code="401">Not signed with the workspace's secret within ten minutes; nothing more is said.</response>
    /// <response code="404">A member was named and none matches.</response>
    /// <response code="409">A member was named and more than one matches.</response>
    [HttpPost("catalogue")]
    [EnableRateLimiting("public-interests")]
    [RequestSizeLimit(16 * 1024)]
    [ProducesResponseType(typeof(InterestCatalogueDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<InterestCatalogueDto>> Catalogue(CancellationToken ct)
    {
        var (body, timestamp, signature) = await SignedAsync(ct);
        return Answer(await _interests.CatalogueAsync(body, timestamp, signature, ct));
    }

    /// <summary>Replaces one member's interests with those sent, and notes it in their history; the same again changes nothing.</summary>
    /// <response code="200">What was done: "updated" or "unchanged", with their interests now.</response>
    /// <response code="400">An option not in the catalogue, no member named, or a body that is not the contract's.</response>
    /// <response code="401">Not signed with the workspace's secret within ten minutes; nothing more is said.</response>
    /// <response code="404">No member matches, or the club has no interests field.</response>
    /// <response code="409">More than one member matches, or someone saved the same member's interests at that moment.</response>
    [HttpPost]
    [EnableRateLimiting("public-interests")]
    [RequestSizeLimit(16 * 1024)]
    [ProducesResponseType(typeof(MemberInterestsReceipt), StatusCodes.Status200OK)]
    public async Task<ActionResult<MemberInterestsReceipt>> Set(CancellationToken ct)
    {
        var (body, timestamp, signature) = await SignedAsync(ct);
        return Answer(await _interests.SetAsync(body, timestamp, signature, ct));
    }

    /// <summary>The body as it came (the signature is over it, not over what binding would make of it) and the two headers.</summary>
    private async Task<(string Body, string Timestamp, string Signature)> SignedAsync(CancellationToken ct)
    {
        string body;
        using (var reader = new StreamReader(Request.Body, System.Text.Encoding.UTF8))
            body = await reader.ReadToEndAsync(ct);
        return (body, Request.Headers[WebhookSigning.TimestampHeader].ToString(), Request.Headers[WebhookSigning.SignatureHeader].ToString());
    }

    // Who is refused is told nothing more: not whether the workspace exists, nor what was wrong.
    private ActionResult<T> Answer<T>(Result<T> result) =>
        result.IsFailure && result.Error.Code == "General.Unauthorized" ? Unauthorized() : result.ToActionResult();
}
