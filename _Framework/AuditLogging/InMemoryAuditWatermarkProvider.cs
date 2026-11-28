using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace TKWF.Ext.AuditLogging
{
    /// <summary>
    /// G8 事件水位的默认纯内存实现（ConcurrentDictionary）——不持久化、不建表、不参与 UoW，
    /// <b>非 DataService 薄包装</b>；消费方可 <c>services.Replace</c> 为持久化实现。
    /// <para>命名刻意用 Provider 而非 Store：本类仅是可替换的内存并发注册表，避免被误读为手写 Store 伪层。</para>
    /// </summary>
    internal sealed class InMemoryAuditWatermarkProvider : IAuditWatermarkStore
    {
        private readonly ConcurrentDictionary<string, long> _watermarks = new();

        /// <inheritdoc />
        public Task<long> GetAsync(string name, CancellationToken ct = default)
            => Task.FromResult(_watermarks.TryGetValue(name, out var value) ? value : 0L);

        /// <inheritdoc />
        public Task SetAsync(string name, long value, CancellationToken ct = default)
        {
            _watermarks.AddOrUpdate(name, value, (_, current) => value > current ? value : current);
            return Task.CompletedTask;
        }
    }
}
