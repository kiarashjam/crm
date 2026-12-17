using ACI.Application.Common;
using ACI.Application.DTOs;
using ACI.Application.Interfaces;
using ACI.Application.Services;
using ACI.Domain.Entities;
using Microsoft.Extensions.Logging.Abstractions;

namespace ACI.Application.Tests.Services;

/// <summary>
/// When a lead may be converted, what a conversion remembers, how it is undone, and what
/// of a converted lead can still be edited.
/// </summary>
/// <remarks>
/// A club's salesperson converted a lead before the member had signed and paid. Nothing
/// stopped it, nothing could take it back, and the phases still to record (the signature,
/// the deposit) were locked with the rest of the lead.
/// </remarks>
public class LeadConversionRulesTests
{
    private static readonly Guid User = Guid.NewGuid();
    private static readonly Guid Org = Guid.NewGuid();

    private const string Signed = """{"contractSigned":"yes","signatureDate":"2026-11-22"}""";
    private const string SignedAndPaid = """{"contractSigned":"yes","signatureDate":"2026-11-22","depositStatus":"paid","paymentDate":"2026-11-23"}""";

    private readonly StatusSyncHarness _harness = new StatusSyncHarness().WithStatuses(Org,
        "New", "Attempted Contact", "Contacted", "Connected",
        "Contract Pending", "Awaiting Signature", "Signed", "Lost / Not Interested", "Do Not Contact");
    private readonly Mock<ILeadRepository> _leads = new();
    private readonly Mock<IContactRepository> _contacts = new();
    private readonly Mock<IDealRepository> _deals = new();
    private readonly Mock<ILeadAutomation> _automation = new();
    private readonly Mock<IOrganizationRepository> _organizations = new();
    private readonly Organization _workspace = new() { Id = Org, Name = "Club du Lac" };
    private readonly LeadService _sut;
    private Lead _lead = null!;

    public LeadConversionRulesTests()
    {
        _leads.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), User, Org, It.IsAny<CancellationToken>())).ReturnsAsync(() => _lead);
        _leads.Setup(r => r.UpdateAsync(It.IsAny<Lead>(), User, Org, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Lead l, Guid _, Guid? _, CancellationToken _) => l);
        _contacts.Setup(c => c.GetByEmailAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Contact?)null);
        _contacts.Setup(c => c.AddAsync(It.IsAny<Contact>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Contact c, CancellationToken _) => c);
        _deals.Setup(d => d.AddAsync(It.IsAny<Deal>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Deal d, CancellationToken _) => d);
        _organizations.Setup(o => o.GetByIdAsync(Org, It.IsAny<CancellationToken>())).ReturnsAsync(_workspace);
        _sut = new LeadService(_leads.Object, new Mock<ICompanyRepository>().Object, _contacts.Object,
            _deals.Object, _automation.Object, WorkspaceRecordsMock.InWorkspace().Object,
            _harness.Create(_leads.Object, _automation.Object), NullLogger<LeadService>.Instance,
            _harness.Automations.Object, organizations: _organizations.Object);
    }

    private Lead Given(string status = "New", string? pipeline = null, bool converted = false) => _lead = new Lead
    {
        Id = Guid.NewGuid(), UserId = User, OrganizationId = Org, Name = "Jean Dupont", Email = "jean@example.ch",
        Status = status, PipelineState = pipeline, CreatedAtUtc = DateTime.UtcNow.AddDays(-9),
        IsConverted = converted, ConvertedAtUtc = converted ? DateTime.UtcNow.AddDays(-1) : null,
    };

    private Task<Result<ConvertLeadResult>> Convert(ConvertLeadRequest? request = null) =>
        _sut.ConvertAsync(_lead.Id, User, Org, request ?? new ConvertLeadRequest { CreateContact = true });

    // ---- the workspace's rule

    [Theory]
    [InlineData(null)]
    [InlineData("""{"outreachStatus":"contacted","contactOutcome":"meeting_scheduled","meetingDate":"2026-11-20"}""")]
    [InlineData(Signed)]
    // Paid, but no day: the deposit is not recorded yet.
    [InlineData("""{"contractSigned":"yes","signatureDate":"2026-11-22","depositStatus":"paid"}""")]
    [InlineData("""{"depositStatus":"paid","paymentDate":"2026-11-23"}""")]
    public async Task AWorkspaceThatAsksForTheDepositRefusesALeadWithoutIt(string? pipeline)
    {
        _workspace.ConvertNeedsDeposit = true;
        Given(pipeline: pipeline);

        var result = await Convert(new ConvertLeadRequest { CreateContact = true, CreateDeal = true });

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(DomainErrors.Lead.NotReadyToConvert);
        _lead.IsConverted.Should().BeFalse();
        _contacts.Verify(c => c.AddAsync(It.IsAny<Contact>(), It.IsAny<CancellationToken>()), Times.Never, "a refusal leaves nothing behind");
        _deals.Verify(d => d.AddAsync(It.IsAny<Deal>(), It.IsAny<CancellationToken>()), Times.Never);
        _leads.Verify(r => r.UpdateAsync(It.IsAny<Lead>(), It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ItConvertsOnceTheSignatureAndTheDepositAreRecorded()
    {
        // The first three phases are not asked for: someone who signs and pays at the first visit is a customer.
        _workspace.ConvertNeedsDeposit = true;
        Given(pipeline: SignedAndPaid);

        var result = await Convert();

        result.IsSuccess.Should().BeTrue(result.IsFailure ? result.Error.Description : "");
        _lead.IsConverted.Should().BeTrue();
    }

    [Fact]
    public async Task AWorkspaceThatDoesNotAskConvertsAsItAlwaysHas()
    {
        Given(pipeline: null);

        var result = await Convert();

        result.IsSuccess.Should().BeTrue(result.IsFailure ? result.Error.Description : "");
        _lead.IsConverted.Should().BeTrue();
    }

    [Fact]
    public async Task ALeadAlreadyConvertedIsToldSoBeforeTheRuleIsAsked()
    {
        _workspace.ConvertNeedsDeposit = true;
        Given(pipeline: null, converted: true);

        (await Convert()).Error.Should().Be(DomainErrors.Lead.AlreadyConverted);
    }

    [Fact]
    public async Task APersonalWorkspaceHasNoSuchRule()
    {
        var lead = Given(pipeline: null);
        lead.OrganizationId = null;
        _leads.Setup(r => r.GetByIdAsync(lead.Id, User, null, It.IsAny<CancellationToken>())).ReturnsAsync(lead);
        _leads.Setup(r => r.UpdateAsync(lead, User, null, It.IsAny<CancellationToken>())).ReturnsAsync(lead);

        var result = await _sut.ConvertAsync(lead.Id, User, null, new ConvertLeadRequest { CreateContact = true });

        result.IsSuccess.Should().BeTrue(result.IsFailure ? result.Error.Description : "");
    }

    // ---- what a conversion remembers

    [Fact]
    public async Task AConversionIntoAnExistingDealRemembersThatDeal()
    {
        Given();
        var dealId = Guid.NewGuid();

        var result = await Convert(new ConvertLeadRequest { CreateContact = true, ExistingDealId = dealId });

        result.IsSuccess.Should().BeTrue(result.IsFailure ? result.Error.Description : "");
        result.Value.DealId.Should().Be(dealId);
        _lead.ConvertedToDealId.Should().Be(dealId, "the lead page opens the deal, and the welcome letter is sent from it");
        _deals.Verify(d => d.AddAsync(It.IsAny<Deal>(), It.IsAny<CancellationToken>()), Times.Never, "no second deal is made");
    }

    [Fact]
    public async Task AConversionIntoAnExistingContactRemembersThatContact()
    {
        var lead = Given();
        // The contact made of the lead when it came in, and a note that someone deleted one before.
        lead.ConvertedToContactId = Guid.NewGuid();
        lead.PersonContactRemovedAtUtc = DateTime.UtcNow.AddDays(-3);
        var chosen = new Contact { Id = Guid.NewGuid(), UserId = User, OrganizationId = Org, Name = "Jean Dupont", Email = "j.dupont@example.ch" };
        _contacts.Setup(c => c.GetByIdAsync(chosen.Id, User, Org, It.IsAny<CancellationToken>())).ReturnsAsync(chosen);

        var result = await Convert(new ConvertLeadRequest { ExistingContactId = chosen.Id, CreateDeal = true });

        result.IsSuccess.Should().BeTrue(result.IsFailure ? result.Error.Description : "");
        _lead.ConvertedToContactId.Should().Be(chosen.Id);
        _lead.PersonContactRemovedAtUtc.Should().BeNull("the lead has the contact chosen for it");
        _lead.ConvertedToDealId.Should().Be(result.Value.DealId);
        _contacts.Verify(c => c.AddAsync(It.IsAny<Contact>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---- undoing a conversion

    [Fact]
    public async Task UndoingAConversionOpensTheLeadAndDeletesNothing()
    {
        var lead = Given(converted: true);
        var contactId = Guid.NewGuid();
        lead.ConvertedToContactId = contactId;
        lead.ConvertedToDealId = Guid.NewGuid();
        lead.ConvertedToCompanyId = Guid.NewGuid();

        var result = await _sut.UnconvertAsync(lead.Id, User, Org);

        result.IsSuccess.Should().BeTrue(result.IsFailure ? result.Error.Description : "");
        result.Value.IsConverted.Should().BeFalse();
        result.Value.ConvertedAtUtc.Should().BeNull();
        result.Value.ConvertedToDealId.Should().BeNull("converting again starts from a clean lead");
        result.Value.ConvertedToCompanyId.Should().BeNull();
        result.Value.ConvertedToContactId.Should().Be(contactId, "an open lead has a person contact too, and this is theirs");
        lead.UpdatedByUserId.Should().Be(User);
        lead.UpdatedAtUtc.Should().NotBeNull();
        _contacts.Verify(c => c.DeleteAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Never);
        _deals.Verify(d => d.DeleteAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task UndoingALeadThatIsNotConvertedSaysSo()
    {
        Given();

        var result = await _sut.UnconvertAsync(_lead.Id, User, Org);

        result.Error.Should().Be(DomainErrors.Lead.NotConverted);
        _leads.Verify(r => r.UpdateAsync(It.IsAny<Lead>(), It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task UndoingALeadThatIsNotThereSaysSo()
    {
        _lead = null!;

        (await _sut.UnconvertAsync(Guid.NewGuid(), User, Org)).Error.Should().Be(DomainErrors.Lead.NotFound);
    }

    [Fact]
    public async Task OnceUndoneTheStatusFollowsThePipelineAgain()
    {
        // Signed while it was converted: the status rule leaves a converted lead alone.
        Given(status: "Contacted", pipeline: Signed, converted: true);

        var result = await _sut.UnconvertAsync(_lead.Id, User, Org);

        result.Value.Status.Should().Be("Signed");
        _harness.Events.Should().ContainSingle(e => e.FromStatus == "Contacted" && e.ToStatus == "Signed" && e.ChangedByUserId == User);
    }

    [Fact]
    public async Task AnUndoOnALeadSavedMeanwhileIsMadeOnTheNewerCopy()
    {
        var stale = Given(converted: true);
        var fresh = new Lead
        {
            Id = stale.Id, UserId = User, OrganizationId = Org, Name = stale.Name, Email = stale.Email, Status = "New",
            IsConverted = true, ConvertedAtUtc = stale.ConvertedAtUtc, ConvertedToDealId = Guid.NewGuid(),
            Description = "Saved by a colleague a moment ago",
        };
        _leads.SetupSequence(r => r.GetByIdAsync(stale.Id, User, Org, It.IsAny<CancellationToken>()))
            .ReturnsAsync(stale).ReturnsAsync(fresh).ReturnsAsync(fresh);
        _leads.Setup(r => r.UpdateAsync(stale, User, Org, It.IsAny<CancellationToken>())).ThrowsAsync(new ConcurrencyConflictException());

        var result = await _sut.UnconvertAsync(stale.Id, User, Org);

        result.IsSuccess.Should().BeTrue(result.IsFailure ? result.Error.Description : "");
        fresh.IsConverted.Should().BeFalse();
        fresh.ConvertedToDealId.Should().BeNull();
        result.Value.Description.Should().Be("Saved by a colleague a moment ago", "their change is kept");
    }

    [Fact]
    public async Task AnUndoThatAnotherRequestFinishedFirstSaysSo()
    {
        var stale = Given(converted: true);
        var undone = new Lead { Id = stale.Id, UserId = User, OrganizationId = Org, Name = stale.Name, Email = stale.Email, Status = "New" };
        _leads.SetupSequence(r => r.GetByIdAsync(stale.Id, User, Org, It.IsAny<CancellationToken>())).ReturnsAsync(stale).ReturnsAsync(undone);
        _leads.Setup(r => r.UpdateAsync(It.IsAny<Lead>(), User, Org, It.IsAny<CancellationToken>())).ThrowsAsync(new ConcurrencyConflictException());

        var result = await _sut.UnconvertAsync(stale.Id, User, Org);

        result.Error.Should().Be(DomainErrors.Lead.NotConverted);
        _leads.Verify(r => r.UpdateAsync(It.IsAny<Lead>(), User, Org, It.IsAny<CancellationToken>()), Times.Once,
            "a lead already open is not written again");
    }

    // ---- what of a converted lead can still be edited

    [Fact]
    public async Task TheDepositCanBeRecordedOnAConvertedLead()
    {
        var lead = Given(status: "Contacted", pipeline: Signed, converted: true);
        var contactId = Guid.NewGuid();
        lead.ConvertedToContactId = contactId;

        var result = await _sut.UpdateAsync(lead.Id, User, Org, new UpdateLeadRequest
        {
            PipelineState = """{"depositStatus":"paid","paymentDate":"2026-11-23"}""",
        });

        result.IsSuccess.Should().BeTrue(result.IsFailure ? result.Error.Description : "");
        LeadPhases.ReadyToConvert(result.Value.PipelineState).Should().BeTrue("the step is merged into the phases already recorded");
        result.Value.IsConverted.Should().BeTrue();
        result.Value.Status.Should().Be("Contacted", "a converted lead's status is left alone");
        result.Value.ConvertedToContactId.Should().Be(contactId);
        _harness.Events.Should().BeEmpty();
        _contacts.Verify(c => c.EnsurePersonContactAsync(It.IsAny<Lead>(), It.IsAny<CancellationToken>()), Times.Never,
            "that would point the lead back at the contact made from it");
        _automation.Verify(a => a.RescoreAsync(It.IsAny<Lead>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AnythingElseOnAConvertedLeadIsStillRefused()
    {
        Given(pipeline: Signed, converted: true);

        var name = await _sut.UpdateAsync(_lead.Id, User, Org, new UpdateLeadRequest { Name = "Jean D." });
        var both = await _sut.UpdateAsync(_lead.Id, User, Org, new UpdateLeadRequest { PipelineState = SignedAndPaid, Status = "Signed" });
        var cleared = new UpdateLeadRequest { PipelineState = SignedAndPaid };
        cleared.NullsSent.Add(nameof(UpdateLeadRequest.Phone));
        var clearing = await _sut.UpdateAsync(_lead.Id, User, Org, cleared);

        name.Error.Should().Be(DomainErrors.Lead.AlreadyConverted);
        both.Error.Should().Be(DomainErrors.Lead.AlreadyConverted);
        clearing.Error.Should().Be(DomainErrors.Lead.AlreadyConverted);
        _lead.PipelineState.Should().Be(Signed, "nothing of a refused edit is kept");
        _leads.Verify(r => r.UpdateAsync(It.IsAny<Lead>(), It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task APhaseEditFromAnOlderReadOfAConvertedLeadIsRefused()
    {
        Given(pipeline: Signed, converted: true);
        _lead.Version = Guid.NewGuid();

        var result = await _sut.UpdateAsync(_lead.Id, User, Org, new UpdateLeadRequest { PipelineState = SignedAndPaid, Version = Guid.NewGuid() });

        result.Error.Should().Be(DomainErrors.Lead.Changed);
    }

    [Fact]
    public async Task APhaseEditOnAConvertedLeadSavedMeanwhileIsRefused()
    {
        Given(pipeline: Signed, converted: true);
        _leads.Setup(r => r.UpdateAsync(It.IsAny<Lead>(), User, Org, It.IsAny<CancellationToken>())).ThrowsAsync(new ConcurrencyConflictException());

        var result = await _sut.UpdateAsync(_lead.Id, User, Org, new UpdateLeadRequest { PipelineState = SignedAndPaid });

        result.Error.Should().Be(DomainErrors.Lead.Changed);
    }

    [Fact]
    public void AnEditChangesOnlyThePipelineWhenNothingElseIsSetOrTakenOff()
    {
        new UpdateLeadRequest { PipelineState = Signed }.ChangesOnlyThePipeline().Should().BeTrue();
        new UpdateLeadRequest { PipelineState = "" }.ChangesOnlyThePipeline().Should().BeTrue("clearing the pipeline is a change to it");
        new UpdateLeadRequest { PipelineState = Signed, Version = Guid.NewGuid() }.ChangesOnlyThePipeline().Should().BeTrue("the version changes nothing");

        new UpdateLeadRequest().ChangesOnlyThePipeline().Should().BeFalse("no pipeline is sent");
        new UpdateLeadRequest { Name = "Jean" }.ChangesOnlyThePipeline().Should().BeFalse();
        new UpdateLeadRequest { PipelineState = Signed, Status = "Signed" }.ChangesOnlyThePipeline().Should().BeFalse();
        new UpdateLeadRequest { PipelineState = Signed, LeadScore = 80 }.ChangesOnlyThePipeline().Should().BeFalse();
        new UpdateLeadRequest { PipelineState = Signed, Seats = 40 }.ChangesOnlyThePipeline().Should().BeFalse();
        new UpdateLeadRequest { PipelineState = Signed, CompanyId = Guid.NewGuid() }.ChangesOnlyThePipeline().Should().BeFalse();
        new UpdateLeadRequest { PipelineState = Signed, Origin = "import" }.ChangesOnlyThePipeline().Should().BeFalse();
        new UpdateLeadRequest { PipelineState = Signed, RunAutomations = true }.ChangesOnlyThePipeline().Should().BeFalse();

        var takesOff = new UpdateLeadRequest { PipelineState = Signed };
        takesOff.NullsSent.Add(nameof(UpdateLeadRequest.Description));
        takesOff.ChangesOnlyThePipeline().Should().BeFalse("a field sent as null is taken off");
    }
}
