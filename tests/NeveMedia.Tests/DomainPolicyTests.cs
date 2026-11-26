using NeveMedia.Application;
using NeveMedia.Domain;

namespace NeveMedia.Tests;

public class DomainPolicyTests
{
    public static IEnumerable<object[]> ArtifactTransitions()
    {
        var expected = new Dictionary<ArtifactState, ArtifactState[]>
        {
            [ArtifactState.Writing] = [ArtifactState.Finalizing, ArtifactState.Recoverable, ArtifactState.Missing],
            [ArtifactState.Finalizing] = [ArtifactState.Ready, ArtifactState.Recoverable, ArtifactState.Missing],
            [ArtifactState.Ready] = [ArtifactState.Expiring, ArtifactState.Missing],
            [ArtifactState.Recoverable] = [ArtifactState.Finalizing, ArtifactState.Expiring, ArtifactState.Missing],
            [ArtifactState.Expiring] = [ArtifactState.Ready, ArtifactState.Recoverable, ArtifactState.DeletePending, ArtifactState.Deleted, ArtifactState.Missing],
            [ArtifactState.DeletePending] = [ArtifactState.Deleted],
            [ArtifactState.Deleted] = [], [ArtifactState.Missing] = [ArtifactState.Recoverable]
        };
        foreach (var from in Enum.GetValues<ArtifactState>())
            foreach (var to in Enum.GetValues<ArtifactState>()) yield return [from, to, expected[from].Contains(to)];
    }

    [Theory, MemberData(nameof(ArtifactTransitions))]
    public void Artifact_transition_table_is_enforced(ArtifactState from, ArtifactState to, bool allowed)
    {
        var a = new MediaArtifact(EntityId.New(), 1, "test.mp4", ArtifactOwnership.ManagedTemporary, DateTimeOffset.UtcNow, from)
            { IntegrityStatus = IntegrityStatus.Verified };
        if (allowed) Assert.Equal(to, a.TransitionTo(to).State);
        else Assert.Throws<InvalidStateTransitionException>(() => a.TransitionTo(to));
        Assert.Equal(from, a.State);
    }

    [Fact]
    public void Ready_requires_verification()
    {
        var a = new MediaArtifact(EntityId.New(), 1, "test.mp4", ArtifactOwnership.ManagedTemporary, DateTimeOffset.UtcNow, ArtifactState.Finalizing);
        Assert.Throws<InvalidOperationException>(() => a.TransitionTo(ArtifactState.Ready));
    }

    [Theory]
    [InlineData(ArtifactState.Writing)] [InlineData(ArtifactState.Finalizing)] [InlineData(ArtifactState.Recoverable)]
    [InlineData(ArtifactState.Expiring)] [InlineData(ArtifactState.DeletePending)] [InlineData(ArtifactState.Deleted)] [InlineData(ArtifactState.Missing)]
    public void Only_ready_can_be_used(ArtifactState state)
    {
        var a = new MediaArtifact(EntityId.New(), 1, "x", ArtifactOwnership.ManagedTemporary, DateTimeOffset.UtcNow, state);
        Assert.Throws<InvalidOperationException>(a.EnsureReady);
    }

    [Theory]
    [InlineData(RecordingState.Idle, RecordingState.Recording, false)]
    [InlineData(RecordingState.Preparing, RecordingState.Recording, true)]
    [InlineData(RecordingState.Recording, RecordingState.Paused, true)]
    [InlineData(RecordingState.Paused, RecordingState.Recording, true)]
    [InlineData(RecordingState.Stopping, RecordingState.Finalizing, true)]
    [InlineData(RecordingState.Finalizing, RecordingState.Completed, true)]
    [InlineData(RecordingState.Completed, RecordingState.Recording, false)]
    [InlineData(RecordingState.Failed, RecordingState.Recording, false)]
    public void Recording_transitions(RecordingState from, RecordingState to, bool allowed)
    {
        var s = new RecordingSession(EntityId.New(), from, [], "quick", null, 0, [], null);
        if (allowed) Assert.Equal(to, s.TransitionTo(to).State);
        else Assert.Throws<InvalidStateTransitionException>(() => s.TransitionTo(to));
    }

    [Theory]
    [InlineData(JobState.Queued, JobState.Running, true)] [InlineData(JobState.Running, JobState.Succeeded, true)]
    [InlineData(JobState.Running, JobState.Cancelling, true)] [InlineData(JobState.Cancelling, JobState.Cancelled, true)]
    [InlineData(JobState.Cancelled, JobState.Running, false)] [InlineData(JobState.Failed, JobState.Succeeded, false)]
    public void Job_transitions(JobState from, JobState to, bool allowed)
    {
        var j = new Job(EntityId.New(), "Export", from, [], null, 0, 0, false, null);
        if (allowed) Assert.Equal(to, j.TransitionTo(to).State);
        else Assert.Throws<InvalidStateTransitionException>(() => j.TransitionTo(to));
    }

    [Fact]
    public void Clipboard_cannot_republish_superseded_packet()
    {
        var p = new ClipboardPacket(EntityId.New(), EntityId.New(), 1, [], "marker", ClipboardPacketState.Superseded,
            DateTimeOffset.UtcNow, null, DateTimeOffset.UtcNow);
        Assert.Throws<InvalidStateTransitionException>(() => p.TransitionTo(ClipboardPacketState.Published));
    }

    private static MediaArtifact Ready(FakeClock clock) => new(EntityId.New(), 1, "x.mp4", ArtifactOwnership.ManagedTemporary,
        clock.UtcNow, ArtifactState.Ready) { IntegrityStatus = IntegrityStatus.Verified };

    [Fact]
    public void Ready_retention_is_24_hours()
    {
        var clock = new FakeClock();
        Assert.Equal(clock.UtcNow.AddHours(24), new RetentionPolicy(clock).OnReady(Ready(clock)).RetainUntilUtc);
    }
    [Fact]
    public void Sharing_later_grants_24_hours_from_publication()
    {
        var clock = new FakeClock(); var policy = new RetentionPolicy(clock);
        var a = policy.OnReady(Ready(clock)); clock.Advance(TimeSpan.FromHours(12));
        var shared = policy.OnShared(a);
        Assert.Equal(clock.UtcNow.AddHours(24), shared.RetainUntilUtc); Assert.True(shared.HasBeenShared);
    }
    [Theory]
    [InlineData(24)] [InlineData(168)]
    public void Manual_extension_adds_to_existing_deadline(int hours)
    {
        var clock = new FakeClock(); var policy = new RetentionPolicy(clock); var a = policy.OnReady(Ready(clock));
        Assert.Equal(a.RetainUntilUtc!.Value.AddHours(hours), policy.Extend(a, TimeSpan.FromHours(hours)).RetainUntilUtc);
    }
    [Fact]
    public void Regranting_never_shortens_extended_deadline()
    {
        var clock = new FakeClock(); var policy = new RetentionPolicy(clock);
        var a = policy.Extend(policy.OnReady(Ready(clock)), TimeSpan.FromDays(7));
        Assert.Equal(a.RetainUntilUtc, policy.OnReady(a).RetainUntilUtc);
        Assert.Equal(a.RetainUntilUtc, policy.OnShared(a).RetainUntilUtc);
    }
    [Fact]
    public void Expired_extension_starts_from_now()
    {
        var clock = new FakeClock(); var a = Ready(clock) with { RetainUntilUtc = clock.UtcNow.AddDays(-2) };
        Assert.Equal(clock.UtcNow.AddHours(24), new RetentionPolicy(clock).Extend(a, TimeSpan.FromHours(24)).RetainUntilUtc);
    }
    [Fact]
    public void Recoverable_retention_is_seven_days()
    {
        var clock = new FakeClock(); var a = Ready(clock).TransitionTo(ArtifactState.Missing).TransitionTo(ArtifactState.Recoverable);
        Assert.Equal(clock.UtcNow.AddDays(7), new RetentionPolicy(clock).OnRecoverable(a).RetainUntilUtc);
    }
    [Fact]
    public void Arbitrary_extension_is_rejected()
    {
        var clock = new FakeClock(); Assert.Throws<ArgumentOutOfRangeException>(() => new RetentionPolicy(clock).Extend(Ready(clock), TimeSpan.FromMinutes(1)));
    }

    [Theory]
    [InlineData(800, 0, 100, 101, false, true, "CacheQuotaExceeded")]
    [InlineData(600, 0, 100, 100, true, false, null)]
    [InlineData(601, 0, 100, 100, true, true, null)]
    [InlineData(600, 200, 100, 100, true, true, null)]
    [InlineData(600, 201, 100, 100, false, true, "CacheQuotaExceeded")]
    public void Quota_accounts_for_source_output_and_existing_reservations(long used, long reserved, long source, long output,
        bool accepted, bool warn, string? reason)
    {
        var result = new QuotaPolicy(1000, 100).Evaluate(used, reserved, source, output, [new("disk", 10000, 0, source, output)]);
        Assert.Equal(accepted, result.Accepted); Assert.Equal(warn, result.Warn); Assert.Equal(reason, result.Reason);
    }
    [Fact]
    public void Disk_reserve_blocks_job_even_with_cache_capacity()
    {
        var result = new QuotaPolicy(1000, 100).Evaluate(0, 0, 200, 200, [new("disk", 499, 0, 200, 200)]);
        Assert.False(result.Accepted); Assert.Equal("DiskReserveInsufficient", result.Reason);
    }
    [Fact]
    public void Separate_output_disk_must_also_have_reserve()
    {
        var result = new QuotaPolicy(1000, 100).Evaluate(100, 0, 100, 200,
            [new("source", 10000, 0, 100, 0), new("output", 299, 0, 0, 200)]);
        Assert.False(result.Accepted);
    }
    [Fact]
    public void Huge_estimates_cannot_overflow_into_acceptance()
    {
        var result = new QuotaPolicy().Evaluate(long.MaxValue, long.MaxValue, long.MaxValue, long.MaxValue,
            [new("disk", long.MaxValue, 0, long.MaxValue, long.MaxValue)]);
        Assert.False(result.Accepted);
    }
    [Fact]
    public void Unaccounted_volume_output_is_rejected() => Assert.Throws<ArgumentException>(() =>
        new QuotaPolicy().Evaluate(0, 0, 0, 100, [new("disk", long.MaxValue, 0, 0, 0)]));
    [Fact]
    public void Negative_byte_estimates_are_rejected() => Assert.Throws<ArgumentOutOfRangeException>(() =>
        new QuotaPolicy().Evaluate(0, 0, -1, 0, [new("disk", long.MaxValue, 0, 0, 0)]));
}
