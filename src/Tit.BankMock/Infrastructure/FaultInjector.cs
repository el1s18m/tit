namespace Tit.BankMock.Infrastructure;

/// <summary>
/// Управляемые сбои для демонстрации обработки ошибок.
/// </summary>
public sealed class FaultInjector
{
    private readonly Lock _gate = new();
    private string? _mode;
    private int _remaining;

    public static readonly string[] Modes = ["500", "timeout", "empty"];

    public void Set(string mode, int count)
    {
        lock (_gate)
        {
            _mode = mode;
            _remaining = Math.Max(count, 1);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _mode = null;
            _remaining = 0;
        }
    }

    /// <summary>Забирает следующий запланированный сбой, если он есть.</summary>
    public string? TakeNext()
    {
        lock (_gate)
        {
            if (_mode is null || _remaining <= 0)
                return null;

            _remaining--;
            var mode = _mode;

            if (_remaining == 0)
                _mode = null;

            return mode;
        }
    }

    public object Snapshot()
    {
        lock (_gate)
        {
            return new { mode = _mode, remaining = _remaining };
        }
    }
}
