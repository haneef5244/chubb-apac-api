using Claims.Application.Models;
using Claims.Application.Services;
using Claims.Domain.Entities;
using Claims.Domain.Enums;
using Claims.Domain.Events;
using Claims.Domain.Exceptions;

namespace Claims.Application.Tests;

public sealed class ClaimServiceTests
{
    // 2026-12-20 02:00 UTC = 10:00 in Singapore.
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 2, 0, 0, TimeSpan.Zero);
    private readonly FixedClock _clock = new(Now);
    private readonly FakeStore _store = new();
    private readonly ClaimService _service;

    private static readonly Guid ClaimantId = Guid.NewGuid();
    private static readonly Guid OfficerId = Guid.NewGuid();
    private static readonly Guid OtherOfficerId = Guid.NewGuid();
    private static readonly Guid ManagerId = Guid.NewGuid();

    private static Decider Officer(Guid id) => new(id, CanDecideAny: false, CanDecideAssigned: true);
    private static readonly Decider Manager = new(ManagerId, CanDecideAny: true, CanDecideAssigned: true);

    public ClaimServiceTests() => _service = new ClaimService(_store, _store, _store, _store, _clock);

    private static ClaimDetails Details(
        Market market = Market.SG, decimal amount = 5000m, DateOnly? incident = null, string description = "Rear-ended at a junction") =>
        new(market, ClaimType.Motor, incident ?? new DateOnly(2026, 12, 18), description, amount);

    private Task<Claim> Submitted(decimal amount = 5000m) => _service.SubmitAsync(ClaimantId, Details(amount: amount));

    private async Task<Claim> UnderReview(decimal amount = 5000m)
    {
        var claim = await Submitted(amount);
        _store.Officers.Enqueue(OfficerId);
        await _service.AssignAsync(claim.Id);
        return claim;
    }

    // ───────────── Submit ─────────────

    [Fact]
    public async Task Submit_creates_a_submitted_claim_with_timeline_and_event()
    {
        var claim = await Submitted();

        Assert.Same(claim, _store.Claims[claim.Id]);
        Assert.Equal(ClaimStatus.Submitted, claim.Status);
        Assert.Equal("SG-MTR-2026-000123", claim.ClaimNumber);
        Assert.Equal("SGD", claim.Currency);
        Assert.Equal(Now, claim.SubmittedAt);
        Assert.Null(claim.AssignedOfficerId);

        var change = Assert.Single(claim.StatusChanges);
        Assert.Equal(claim.Id, change.ClaimId);
        Assert.Null(change.FromStatus);
        Assert.Equal(ClaimStatus.Submitted, change.ToStatus);
        Assert.Equal(ActorType.Claimant, change.ActorType);
        Assert.Equal(ClaimantId, change.ActorId);

        var evt = Assert.IsType<ClaimSubmitted>(Assert.Single(_store.Events));
        Assert.Equal(claim.Id, evt.ClaimId);
        Assert.Equal(5000m, evt.ClaimedAmount);
    }

    [Theory]
    [InlineData(Market.HK, ClaimType.Property, "HK-PRP-2026-000123", "HKD")]
    [InlineData(Market.AU, ClaimType.Motor, "AU-MTR-2026-000123", "AUD")]
    [InlineData(Market.ID, ClaimType.Motor, "ID-MTR-2026-000123", "IDR")]
    public async Task Submit_derives_claim_number_and_currency_from_market(Market market, ClaimType type, string number, string currency)
    {
        var claim = await _service.SubmitAsync(ClaimantId, Details(market) with { Type = type });

        Assert.Equal(number, claim.ClaimNumber);
        Assert.Equal(currency, claim.Currency);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("100.123")]
    public async Task Submit_rejects_invalid_amounts(string amount)
    {
        await Assert.ThrowsAsync<DomainValidationException>(() =>
            _service.SubmitAsync(ClaimantId, Details(amount: decimal.Parse(amount))));
        Assert.Empty(_store.Claims);
    }

    [Fact]
    public async Task Submit_rejects_a_future_incident_date()
    {
        await Assert.ThrowsAsync<DomainValidationException>(() =>
            _service.SubmitAsync(ClaimantId, Details(incident: new DateOnly(2026, 12, 21))));
    }

    [Fact]
    public async Task Submit_uses_the_markets_local_date_not_utc()
    {
        // 2026-12-19 23:30 UTC is already 2026-12-20 07:30 in Singapore.
        _clock.Now = new DateTimeOffset(2026, 12, 19, 23, 30, 0, TimeSpan.Zero);

        var claim = await _service.SubmitAsync(ClaimantId, Details(Market.SG, incident: new DateOnly(2026, 12, 20)));

        Assert.Equal(ClaimStatus.Submitted, claim.Status);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Submit_requires_a_description(string description)
    {
        await Assert.ThrowsAsync<DomainValidationException>(() =>
            _service.SubmitAsync(ClaimantId, Details(description: description)));
    }

    // ───────────── Assign ─────────────

    [Fact]
    public async Task Assign_moves_to_under_review_and_records_system_change()
    {
        var claim = await Submitted();
        _store.Officers.Enqueue(OfficerId);

        var result = await _service.AssignAsync(claim.Id);

        Assert.Equal(AssignmentResult.Assigned, result);
        Assert.Equal(ClaimStatus.UnderReview, claim.Status);
        Assert.Equal(OfficerId, claim.AssignedOfficerId);
        Assert.Equal(Now, claim.AssignedAt);

        var change = claim.StatusChanges.Last();
        Assert.Equal(ClaimStatus.Submitted, change.FromStatus);
        Assert.Equal(ClaimStatus.UnderReview, change.ToStatus);
        Assert.Equal(ActorType.System, change.ActorType);
        Assert.Null(change.ActorId);

        var evt = Assert.IsType<ClaimAssigned>(_store.Events.Last());
        Assert.Equal(OfficerId, evt.OfficerId);
    }

    [Fact]
    public async Task Assign_again_is_a_no_op_for_redelivered_events()
    {
        var claim = await UnderReview();
        var saves = _store.SaveCount;
        _store.Officers.Enqueue(OtherOfficerId);

        var result = await _service.AssignAsync(claim.Id);

        Assert.Equal(AssignmentResult.AlreadyAssigned, result);
        Assert.Equal(OfficerId, claim.AssignedOfficerId);
        Assert.Equal(saves, _store.SaveCount);
    }

    [Fact]
    public async Task Assign_with_no_officers_changes_nothing()
    {
        var claim = await Submitted();
        var saves = _store.SaveCount;

        var result = await _service.AssignAsync(claim.Id);

        Assert.Equal(AssignmentResult.NoOfficerAvailable, result);
        Assert.Equal(ClaimStatus.Submitted, claim.Status);
        Assert.Equal(saves, _store.SaveCount);
    }

    [Fact]
    public async Task Unknown_claim_is_not_found()
    {
        await Assert.ThrowsAsync<NotFoundException>(() => _service.AssignAsync(Guid.NewGuid()));
        await Assert.ThrowsAsync<NotFoundException>(() => _service.ApproveAsync(Guid.NewGuid(), Manager, 1m, null));
    }

    // ───────────── Approve ─────────────

    [Fact]
    public async Task Assigned_officer_can_approve_partially()
    {
        var claim = await UnderReview(amount: 5000m);

        await _service.ApproveAsync(claim.Id, Officer(OfficerId), 3500m, " Excess deducted ");

        Assert.Equal(ClaimStatus.Approved, claim.Status);
        Assert.Equal(3500m, claim.ApprovedAmount);
        Assert.Equal("Excess deducted", claim.DecisionReason);
        Assert.Equal(OfficerId, claim.DecidedById);
        Assert.Equal(Now, claim.DecidedAt);

        var change = claim.StatusChanges.Last();
        Assert.Equal(ClaimStatus.Approved, change.ToStatus);
        Assert.Equal(ActorType.Staff, change.ActorType);
        Assert.Equal(OfficerId, change.ActorId);

        Assert.Contains(_store.Events, e => e is ClaimApproved { ApprovedAmount: 3500m });
    }

    [Fact]
    public async Task Approve_cannot_exceed_claimed_amount()
    {
        var claim = await UnderReview(amount: 5000m);

        await Assert.ThrowsAsync<DomainValidationException>(() =>
            _service.ApproveAsync(claim.Id, Officer(OfficerId), 5000.01m, null));
        Assert.Equal(ClaimStatus.UnderReview, claim.Status);
    }

    [Fact]
    public async Task Officer_cannot_decide_a_claim_assigned_to_someone_else()
    {
        var claim = await UnderReview();

        await Assert.ThrowsAsync<DomainForbiddenException>(() => _service.ApproveAsync(claim.Id, Officer(OtherOfficerId), 100m, null));
        await Assert.ThrowsAsync<DomainForbiddenException>(() => _service.RejectAsync(claim.Id, Officer(OtherOfficerId), "No cover"));
        Assert.Equal(ClaimStatus.UnderReview, claim.Status);
    }

    [Fact]
    public async Task Manager_can_decide_any_claim()
    {
        var claim = await UnderReview();

        await _service.ApproveAsync(claim.Id, Manager, 5000m, null);

        Assert.Equal(ClaimStatus.Approved, claim.Status);
        Assert.Equal(ManagerId, claim.DecidedById);
        Assert.Equal(OfficerId, claim.AssignedOfficerId); // assignment unchanged
    }

    [Fact]
    public async Task Cannot_decide_a_claim_that_is_not_yet_assigned()
    {
        var claim = await Submitted();

        await Assert.ThrowsAsync<InvalidStateTransitionException>(() => _service.ApproveAsync(claim.Id, Manager, 100m, null));
    }

    [Fact]
    public async Task Decided_claims_are_final()
    {
        var claim = await UnderReview();
        await _service.RejectAsync(claim.Id, Officer(OfficerId), "Policy lapsed");

        await Assert.ThrowsAsync<InvalidStateTransitionException>(() => _service.ApproveAsync(claim.Id, Manager, 100m, null));
        await Assert.ThrowsAsync<InvalidStateTransitionException>(() => _service.RejectAsync(claim.Id, Manager, "Again"));
        _store.Officers.Enqueue(OtherOfficerId);
        Assert.Equal(AssignmentResult.AlreadyAssigned, await _service.AssignAsync(claim.Id));
        Assert.Equal(ClaimStatus.Rejected, claim.Status);
    }

    // ───────────── Reject ─────────────

    [Fact]
    public async Task Reject_records_reason_and_event()
    {
        var claim = await UnderReview();

        await _service.RejectAsync(claim.Id, Officer(OfficerId), "  Policy lapsed before incident date  ");

        Assert.Equal(ClaimStatus.Rejected, claim.Status);
        Assert.Equal("Policy lapsed before incident date", claim.DecisionReason);
        Assert.Null(claim.ApprovedAmount);
        Assert.Equal("Policy lapsed before incident date", claim.StatusChanges.Last().Note);
        Assert.Contains(_store.Events, e => e is ClaimRejected { Reason: "Policy lapsed before incident date" });
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Reject_requires_a_reason(string reason)
    {
        var claim = await UnderReview();

        await Assert.ThrowsAsync<DomainValidationException>(() => _service.RejectAsync(claim.Id, Officer(OfficerId), reason));
    }

    [Fact]
    public async Task Full_lifecycle_produces_a_complete_timeline_and_one_event_per_step()
    {
        var claim = await UnderReview();
        await _service.ApproveAsync(claim.Id, Officer(OfficerId), 5000m, null);

        Assert.Equal(
            [ClaimStatus.Submitted, ClaimStatus.UnderReview, ClaimStatus.Approved],
            claim.StatusChanges.Select(s => s.ToStatus));
        Assert.Equal(
            [typeof(ClaimSubmitted), typeof(ClaimAssigned), typeof(ClaimApproved)],
            _store.Events.Select(e => e.GetType()));
        Assert.All(_store.Events, e => Assert.Equal(claim.Id, e.ClaimId));
    }
}
