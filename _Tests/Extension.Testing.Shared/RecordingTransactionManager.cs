using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain.Transactions;

namespace TKWF.Ext.Testing.Shared;

/// <summary>
/// 记录型事务管理器（测试约定 §2.2：SQLite 上新增事务类测试默认走 Recording 模式——验证 Begin→Commit/Rollback 调用形态；
/// 物理原子性归 PostgreSQL，不在 SQLite 上搭真实 FreeSqlTransactionManager）。
/// 未 Commit 的 Scope 释放计入 Rollback（对齐释放即回滚语义）。
/// </summary>
public sealed class RecordingTransactionManager : ITransactionManager
{
    private int _begins;
    private int _commits;
    private int _rollbacks;

    public int BeginCount => Volatile.Read(ref _begins);
    public int CommitCount => Volatile.Read(ref _commits);
    public int RollbackCount => Volatile.Read(ref _rollbacks);

    public bool IsActive => false;

    public ITransactionScope Begin(System.Data.IsolationLevel isolationLevel = System.Data.IsolationLevel.Serializable)
    {
        Interlocked.Increment(ref _begins);
        return new Scope(this);
    }

    public Task<ITransactionScope> BeginAsync(
        System.Data.IsolationLevel isolationLevel = System.Data.IsolationLevel.Serializable,
        CancellationToken ct = default)
    {
        Interlocked.Increment(ref _begins);
        return Task.FromResult<ITransactionScope>(new Scope(this));
    }

    private sealed class Scope : ITransactionScope
    {
        private readonly RecordingTransactionManager _owner;
        private bool _completed;

        public Scope(RecordingTransactionManager owner) => _owner = owner;

        public bool IsActive => !_completed;

        public void Commit()
        {
            if (_completed) return;
            _completed = true;
            Interlocked.Increment(ref _owner._commits);
        }

        public Task CommitAsync(CancellationToken ct = default)
        {
            Commit();
            return Task.CompletedTask;
        }

        public Task RollbackAsync(CancellationToken ct = default)
        {
            if (!_completed)
            {
                _completed = true;
                Interlocked.Increment(ref _owner._rollbacks);
            }
            return Task.CompletedTask;
        }

        public void Rollback()
        {
            if (!_completed)
            {
                _completed = true;
                Interlocked.Increment(ref _owner._rollbacks);
            }
        }

        public void Dispose()
        {
            if (!_completed)
            {
                _completed = true;
                Interlocked.Increment(ref _owner._rollbacks);
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
