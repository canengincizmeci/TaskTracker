namespace TaskTracker.Bussiness.Abstract;

public sealed class PersonalDataExportOptions
{
    public const string SectionName = "PersonalDataExport";

    public string RootPath { get; set; } = "App_Data/personal-data-exports";
    public int ArchiveLifetimeHours { get; set; } = 24;
    public int MaxRequestsPer24Hours { get; set; } = 5;
    public int MaxAttempts { get; set; } = 3;
    public int LeaseSeconds { get; set; } = 120;
    public int PollIntervalSeconds { get; set; } = 2;
    public bool ProcessingEnabled { get; set; } = true;
}

public sealed record SavedExportArchive(string StorageKey, long SizeBytes, string Sha256);

public interface IPersonalDataExportStore
{
    Task<SavedExportArchive> SaveAsync(Func<Stream, CancellationToken, Task> writeArchive, CancellationToken cancellationToken);
    Stream OpenRead(string storageKey);
    bool Exists(string storageKey);
    void Delete(string storageKey);
}
