using SmartOB.SharedKernel.Abstractions;

namespace SmartOB.Infrastructure.Security;

public sealed class NoOpVirusScanner : IVirusScanner
{
    public Task<VirusScanResult> ScanAsync(Stream content, string fileName, CancellationToken cancellationToken = default) =>
        Task.FromResult(new VirusScanResult(true));
}
