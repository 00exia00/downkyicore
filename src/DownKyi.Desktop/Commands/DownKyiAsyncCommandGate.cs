using System;
using System.Collections.Generic;
using System.ComponentModel;

namespace DownKyi.Commands;

internal sealed class DownKyiAsyncCommandGate : INotifyPropertyChanged
{
    private readonly object _sync = new();
    private readonly HashSet<object> _executingScopes = [];
    private object _scope = new();

    public event EventHandler? IsExecutingChanged;

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsExecuting
    {
        get
        {
            lock (_sync)
            {
                return _executingScopes.Contains(_scope);
            }
        }
    }

    public void SetScope(object scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        lock (_sync)
        {
            _scope = scope;
        }

        NotifyStateChanged();
    }

    internal bool TryEnter(out object scope)
    {
        lock (_sync)
        {
            scope = _scope;
            if (!_executingScopes.Add(scope))
            {
                return false;
            }
        }

        NotifyStateChanged();
        return true;
    }

    internal void Exit(object scope)
    {
        lock (_sync)
        {
            if (!_executingScopes.Remove(scope))
            {
                return;
            }
        }

        NotifyStateChanged();
    }

    private void NotifyStateChanged()
    {
        IsExecutingChanged?.Invoke(this, EventArgs.Empty);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExecuting)));
    }
}
