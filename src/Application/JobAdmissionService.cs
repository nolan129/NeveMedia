using System.Text.Json;
using NeveMedia.Domain;

namespace NeveMedia.Application;

public sealed record JobReservation(string JobId, long SourceBytes, long OutputBytes, IReadOnlyList<VolumeReservation> Volumes);

/// <summary>Persist the reservation before accepting work; workers may start only after Accepted is returned.
/// Source/output estimates include simultaneous recording and finalize buffers. Finish jobs via SaveJob so
/// subsequent admissions can release their reservations.</summary>
public sealed class JobAdmissionService(IArtifactStore store, ICleanupService cleanup, QuotaPolicy policy)
{
    private const string LedgerKey = "storage.jobReservations.v1";
    public async Task<QuotaDecision> TryAdmitAsync(Job job, long sourceBytes, long outputBytes,
        IReadOnlyList<VolumeReservation> volumes, CancellationToken cancellationToken = default)
    {
        if (job.State != JobState.Queued) throw new ArgumentException("New jobs must be queued.", nameof(job));
        EntityId.Validate(job.Id);
        await cleanup.RunAsync(cancellationToken);
        return await store.ExecuteAsync(async session =>
        {
            var jobs = session.GetJobs().ToDictionary(j => j.Id);
            var ledger = JsonSerializer.Deserialize<List<JobReservation>>(session.GetSetting(LedgerKey) ?? "[]") ?? [];
            // An intent without a job can be a crash between reservation and job creation. Retain it
            // conservatively; only an explicit terminal job releases its promised capacity.
            ledger.RemoveAll(r => jobs.TryGetValue(r.JobId, out var previous) && !previous.IsActive);
            var existing = ledger.SingleOrDefault(r => r.JobId == job.Id);
            if (existing is not null)
            {
                if (existing.SourceBytes != sourceBytes || existing.OutputBytes != outputBytes || JsonSerializer.Serialize(existing.Volumes) != JsonSerializer.Serialize(volumes))
                    throw new InvalidOperationException("Job retry changed its reservation.");
                if (!jobs.ContainsKey(job.Id)) session.SaveJob(job);
                var committed = ledger.Sum(r => checked(r.SourceBytes + r.OutputBytes));
                return new QuotaDecision(true, (decimal)committed * 5 > (decimal)policy.QuotaBytes * 4, null, committed);
            }
            if (jobs.ContainsKey(job.Id)) throw new InvalidOperationException("Job ID already exists.");
            long used = 0;
            for (var offset = 0; ; offset += 100)
            {
                var page = session.ListArtifacts(offset);
                foreach (var artifact in page.Where(a => a.Ownership == ArtifactOwnership.ManagedTemporary && a.State is not (ArtifactState.Deleted or ArtifactState.Missing)))
                    used = checked(used + artifact.Bytes);
                if (page.Count < 100) break;
            }
            var reserved = ledger.Sum(r => checked(r.SourceBytes + r.OutputBytes));
            var diskReservations = volumes.Select(v => v with
            {
                AlreadyReservedBytes = checked(v.AlreadyReservedBytes + ledger.SelectMany(r => r.Volumes)
                    .Where(previous => previous.VolumeId.Equals(v.VolumeId, StringComparison.OrdinalIgnoreCase))
                    .Sum(previous => checked(previous.SourceAdditionalBytes + previous.OutputBytes)))
            }).ToArray();
            var result = policy.Evaluate(used, reserved, sourceBytes, outputBytes, diskReservations);
            if (result.Accepted)
            {
                await session.AtomicAsync(() =>
                {
                    ledger.Add(new JobReservation(job.Id, sourceBytes, outputBytes, volumes));
                    session.SetSetting(LedgerKey, JsonSerializer.Serialize(ledger));
                    session.SaveJob(job);
                    return Task.CompletedTask;
                });
            }
            return result;
        }, cancellationToken);
    }
}
