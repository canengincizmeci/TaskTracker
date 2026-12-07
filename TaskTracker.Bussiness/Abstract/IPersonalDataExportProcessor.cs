namespace TaskTracker.Bussiness.Abstract;

public interface IPersonalDataExportProcessor
{
    Task<bool> ProcessNextAsync(CancellationToken cancellationToken = default);
    Task<int> ExpireReadyArchivesAsync(CancellationToken cancellationToken = default);
}
