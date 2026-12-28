namespace AITool.Modeling3D.Core;

/// <summary>
/// Snapshot-based undo/redo for the whole scene, with a label per state
/// so the history panel can list and jump between states.
/// </summary>
public sealed class History
{
    private readonly List<(SceneDocument Scene, string Label, object? State)> _undo = new();
    private readonly List<(SceneDocument Scene, string Label, object? State)> _redo = new();
    private int _capacity;
    private string _currentLabel = "初期状態";
    private object? _currentState;

    public History(int capacity = 60) => _capacity = Math.Max(1, capacity);

    /// <summary>Maximum undo states kept; shrinking trims the oldest.</summary>
    public int Capacity
    {
        get => _capacity;
        set
        {
            _capacity = Math.Max(1, value);
            while (_undo.Count > _capacity) _undo.RemoveAt(0);
        }
    }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>
    /// Records the state before a change. Call before mutating;
    /// <paramref name="label"/> names the action about to happen.
    /// </summary>
    public void Push(SceneDocument current, string label = "操作",
        object? stateBefore = null)
    {
        _undo.Add((current.Clone(), _currentLabel,
            stateBefore ?? _currentState));
        if (_undo.Count > _capacity) _undo.RemoveAt(0);
        _currentLabel = label;
        _redo.Clear();
    }

    /// <summary>Renames the current state's label (after the action ran).</summary>
    public void RenameCurrent(string label) => _currentLabel = label;

    /// <summary>Records the opaque state (selection) of the current entry.</summary>
    public void SetCurrentState(object? state) => _currentState = state;

    public bool TryUndo(SceneDocument current, object? currentState,
        out SceneDocument scene, out object? state)
    {
        scene = current;
        state = currentState;
        if (_undo.Count == 0) return false;
        _redo.Add((current.Clone(), _currentLabel, currentState));
        var entry = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _currentLabel = entry.Label;
        _currentState = entry.State;
        scene = entry.Scene;
        state = entry.State;
        return true;
    }

    public bool TryRedo(SceneDocument current, object? currentState,
        out SceneDocument scene, out object? state)
    {
        scene = current;
        state = currentState;
        if (_redo.Count == 0) return false;
        _undo.Add((current.Clone(), _currentLabel, currentState));
        var entry = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        _currentLabel = entry.Label;
        _currentState = entry.State;
        scene = entry.Scene;
        state = entry.State;
        return true;
    }

    /// <summary>
    /// All states in chronological order: past states, the current
    /// state (at <see cref="CurrentIndex"/>), then redoable states.
    /// </summary>
    public IReadOnlyList<string> Entries =>
        _undo.Select(e => e.Label)
            .Append(_currentLabel)
            .Concat(_redo.AsEnumerable().Reverse().Select(e => e.Label))
            .ToList();

    public int CurrentIndex => _undo.Count;

    /// <summary>Jumps to the state at <paramref name="index"/> in Entries.</summary>
    public bool TryJumpTo(SceneDocument current, object? currentState,
        int index, out SceneDocument scene, out object? state)
    {
        scene = current;
        state = currentState;
        var moved = false;
        while (CurrentIndex > index &&
               TryUndo(scene, state, out var undone, out var undoneState))
        {
            scene = undone;
            state = undoneState;
            moved = true;
        }
        while (CurrentIndex < index &&
               TryRedo(scene, state, out var redone, out var redoneState))
        {
            scene = redone;
            state = redoneState;
            moved = true;
        }
        return moved;
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
        _currentLabel = "初期状態";
        _currentState = null;
    }
}
