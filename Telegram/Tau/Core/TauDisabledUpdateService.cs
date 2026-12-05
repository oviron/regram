using System.Threading.Tasks;
using Telegram.Services;

namespace Telegram.Tau.Core
{
    public sealed class TauDisabledUpdateService : ICloudUpdateService
    {
        public CloudUpdate NextUpdate => null;

        public Task UpdateAsync(bool force) => Task.CompletedTask;

        public Task<bool> LaunchAsync() => Task.FromResult(false);
    }
}
