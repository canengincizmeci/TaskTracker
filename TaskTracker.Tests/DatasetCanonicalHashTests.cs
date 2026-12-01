using System.Globalization;
using System.Text;
using TaskTracker.Analytics.Worker;
using TaskTracker.Core.Utilities.Enums;

namespace TaskTracker.Tests;

public class DatasetCanonicalHashTests
{
    private static readonly byte[] Key = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();

    [Fact]
    public void Canonical_json_is_invariant_to_property_order_whitespace_decimal_scale_and_thread_culture()
    {
        var jsonA = """
            {
              "zeta": 1,
              "alpha": { "inner_b": true, "inner_a": "value" },
              "items": [ { "y": 2, "x": 1 } ]
            }
            """;
        var jsonB = """{"items":[{"x":1,"y":2}],"alpha":{"inner_a":"value","inner_b":true},"zeta":1}""";

        var bytesA = DatasetCanonicalHash.SerializeCanonicalJson(jsonA);
        var bytesB = DatasetCanonicalHash.SerializeCanonicalJson(jsonB);
        Assert.Equal(Encoding.UTF8.GetString(bytesB), Encoding.UTF8.GetString(bytesA));

        var sample = new
        {
            Timestamp = new DateTime(2026, 11, 30, 14, 5, 9, 120, DateTimeKind.Utc),
            Date = new DateOnly(2026, 12, 1),
            Ratio = 12.5000m,
            Priority = TaskPriority.High
        };
        var equivalent = new
        {
            Timestamp = new DateTime(2026, 11, 30, 14, 5, 9, 120, DateTimeKind.Utc),
            Date = new DateOnly(2026, 12, 1),
            Ratio = 12.5m,
            Priority = TaskPriority.High
        };

        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            var hashes = new HashSet<string>(StringComparer.Ordinal);
            foreach (var name in new[] { "tr-TR", "en-US", "de-DE", "fr-FR" })
            {
                var culture = CultureInfo.GetCultureInfo(name);
                CultureInfo.CurrentCulture = culture;
                CultureInfo.CurrentUICulture = culture;
                var h1 = DatasetCanonicalHash.HashCanonical(sample);
                var h2 = DatasetCanonicalHash.HashCanonical(equivalent);
                Assert.Equal(h1, h2);
                hashes.Add(h1);
            }
            Assert.Single(hashes);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }

    [Fact]
    public void Canonical_numbers_keep_exact_precision_and_arrays_keep_order()
    {
        static byte[] Canonical(string json) => DatasetCanonicalHash.SerializeCanonicalJson(json);

        Assert.Equal(Canonical("[1,0,0.1,1e1000]"), Canonical("[1.000,-0.0,10e-2,100e998]"));
        Assert.NotEqual(Canonical("[1,2]"), Canonical("[2,1]"));
        Assert.NotEqual(Canonical("0.000000000000000000000000000001"), Canonical("0"));
        Assert.NotEqual(Canonical("1.234567890123456789012345678901"), Canonical("1.234567890123456789012345678902"));
        Assert.NotEqual(Canonical("1e1000"), Canonical("2e1000"));
    }

    [Fact]
    public void Row_permutations_produce_identical_dataset_content_hash_and_content_mutations_change_hash()
    {
        var cutoff = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
        var parameters = new DatasetCanonicalHash.ContentHashParameters(
            DatasetContractVersion: "creation_delay_v1",
            EventSchemaVersion: 1,
            ProjectionSchemaVersion: null,
            FeatureContract: DatasetLineageVersions.CreationDelayFeatureContract,
            FeatureSchemaVersion: 1,
            LabelContract: "single_verified_episode_at_cutoff_v1",
            LabelSchemaVersion: 1,
            PredictionAtUtc: null,
            LabelCutoffAtUtc: cutoff);

        var rowA = MakeRow("aaa_task_key", cutoff.AddDays(-3), isLate: false, priority: TaskPriority.Low);
        var rowB = MakeRow("bbb_task_key", cutoff.AddDays(-2), isLate: true, priority: TaskPriority.High);
        var rowC = MakeRow("ccc_task_key", cutoff.AddDays(-1), isLate: false, priority: TaskPriority.Medium);

        var dA = new DatasetCanonicalHash.CanonicalRowDescriptor<CreationDelayRow>("task", rowA.TaskKey, rowA.PredictionAtUtc, rowA);
        var dB = new DatasetCanonicalHash.CanonicalRowDescriptor<CreationDelayRow>("task", rowB.TaskKey, rowB.PredictionAtUtc, rowB);
        var dC = new DatasetCanonicalHash.CanonicalRowDescriptor<CreationDelayRow>("task", rowC.TaskKey, rowC.PredictionAtUtc, rowC);

        var (hash1, ordered1) = DatasetCanonicalHash.ComputeDatasetContentHash(parameters, [dA, dB, dC]);
        var (hash2, ordered2) = DatasetCanonicalHash.ComputeDatasetContentHash(parameters, [dC, dA, dB]);
        var (hash3, ordered3) = DatasetCanonicalHash.ComputeDatasetContentHash(parameters, [dB, dC, dA]);

        Assert.Equal(hash1, hash2);
        Assert.Equal(hash1, hash3);
        Assert.Equal(["aaa_task_key", "bbb_task_key", "ccc_task_key"], ordered1.Select(x => x.Descriptor.SubjectKey));
        Assert.Equal(ordered1.Select(x => x.RowHash), ordered2.Select(x => x.RowHash));
        Assert.Equal(ordered1.Select(x => x.RowHash), ordered3.Select(x => x.RowHash));

        // Mutating label or feature must change dataset_content_hash.
        var mutatedRowB = rowB with { IsLate = false };
        var dBMutated = dB with { CanonicalRowPayload = mutatedRowB };
        var (mutatedHash, _) = DatasetCanonicalHash.ComputeDatasetContentHash(parameters, [dA, dBMutated, dC]);
        Assert.NotEqual(hash1, mutatedHash);

        // Mutating schema version or cutoff parameter must also change dataset_content_hash.
        var (versionMutatedHash, _) = DatasetCanonicalHash.ComputeDatasetContentHash(
            parameters with { FeatureSchemaVersion = 2 }, [dA, dB, dC]);
        Assert.NotEqual(hash1, versionMutatedHash);
    }

    [Fact]
    public void Event_membership_hash_matches_knowledge_checkpoint_digest_and_rejects_non_utc_timestamps()
    {
        var id1 = Guid.Parse("f0000000-0000-0000-0000-000000000002");
        var id2 = Guid.Parse("10000000-0000-0000-0000-000000000001");

        var lineageMembershipHash = DatasetCanonicalHash.ComputeEventMembershipHash([id1, id2, id1]);
        var checkpointDigest = Convert.ToHexStringLower(
            System.Security.Cryptography.SHA256.HashData(
                System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new[] { id2, id1 })));
        Assert.Equal(checkpointDigest, lineageMembershipHash);

        var unspecified = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Unspecified);
        Assert.Throws<ArgumentException>(() => DatasetCanonicalHash.HashCanonical(new { At = unspecified }));

        var subMicrosecond = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc).AddTicks(1);
        Assert.Throws<ArgumentException>(() => DatasetCanonicalHash.HashCanonical(new { At = subMicrosecond }));
    }

    [Fact]
    public void Scope_pseudonyms_and_manifest_signatures_hide_raw_identifiers_and_detect_tampering()
    {
        var scope = DatasetCanonicalHash.BuildScope(Key, new CreationDelayScope(1, 7, 42));
        Assert.Equal("workspace_task", scope.ScopeKind);
        Assert.NotNull(scope.WorkspaceKey);
        Assert.Equal(DatasetCanonicalHash.SignId(Key, "task", 42), scope.TaskKey);
        Assert.DoesNotContain("42", scope.ScopeHash);

        var now = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        var manifest = new DatasetLineageManifest(
            LineageContract: DatasetLineageVersions.Contract,
            LineageSchemaVersion: DatasetLineageVersions.SchemaVersion,
            HashSpecVersion: DatasetLineageVersions.HashSpec,
            DatasetBuildId: Guid.NewGuid(),
            DatasetContractVersion: "creation_delay_v1",
            CreatedAtUtc: now,
            KnowledgeCheckpointId: null,
            PredictionAtUtc: null,
            LabelCutoffAtUtc: now,
            SourceScope: scope,
            ConsentEpoch: new string('a', 64),
            EventSchemaVersion: 1,
            ProjectionSchemaVersion: null,
            FeatureContract: DatasetLineageVersions.CreationDelayFeatureContract,
            FeatureSchemaVersion: 1,
            LabelContract: "single_verified_episode_at_cutoff_v1",
            LabelSchemaVersion: 1,
            BuilderVersion: DatasetLineageVersions.CreationDelayBuilderVersion(new string('b', 40)),
            SourceEventCount: 0,
            SourceEventMembershipHash: DatasetCanonicalHash.ComputeEventMembershipHash([]),
            SourcePayloadHash: DatasetCanonicalHash.ComputeSourcePayloadHash([]),
            RowCount: 0,
            DatasetContentHash: new string('c', 64),
            QualitySummary: new(0, 0, 0, new Dictionary<string, int>(), new Dictionary<string, int>()),
            EligibilitySummary: new("single_verified_episode_at_cutoff_v1", 0, 0, 0, new Dictionary<string, int>(), new Dictionary<string, int>()),
            Checkpoints: [],
            RowProvenance: []);

        var signature = DatasetCanonicalHash.SignManifest(Key, manifest);
        Assert.True(DatasetCanonicalHash.VerifyManifestSignature(Key, manifest, signature));
        Assert.False(DatasetCanonicalHash.VerifyManifestSignature(Key, manifest with { RowCount = 1 }, signature));
        Assert.False(DatasetCanonicalHash.VerifyManifestSignature(Key, manifest with { CreatedAtUtc = now.AddSeconds(1) }, signature));
    }

    private static CreationDelayRow MakeRow(string taskKey, DateTime created, bool isLate, TaskPriority priority)
    {
        var due = created.AddDays(1);
        var completed = due.AddMinutes(isLate ? 10 : -10);
        return new CreationDelayRow(
            TaskKey: taskKey,
            PredictionAtUtc: created,
            SnapshotEventId: Guid.Parse("11111111-2222-3333-4444-555555555555"),
            CreatedAtUtc: created,
            CreatedHourLocal: created.Hour,
            CreatedDayOfWeek: (int)created.DayOfWeek,
            InitialUtcOffsetMinutes: 0,
            OriginalDueAtUtc: due,
            HasInitialDueDate: true,
            InitialPriority: priority,
            InitialPlannedDurationSeconds: 86400,
            InitialPlannedCalendarDays: 1,
            InitialAssignmentState: TaskInitialAssignmentState.Unassigned,
            InitialVisibility: TaskVisibility.Private,
            IsWorkspaceTask: false,
            InitialTitleLength: 10,
            InitialDescriptionLength: 20,
            CompletedAtUtc: completed,
            IsLate: isLate,
            OutcomeKind: "completed_direct",
            LabelCutoffAtUtc: created.AddDays(3),
            EligibilityReason: null,
            DatasetVersion: "creation_delay_v1");
    }
}
