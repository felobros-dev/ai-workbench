using System;
using System.Collections.Generic;

namespace AIWorkbenchForVisualStudio.Core;

/// <summary>Handles completion events arriving before the turn/start response.</summary>
public sealed class TurnTracker
{
    private readonly HashSet<string> finished = new();
    public string? ThreadId { get; private set; }
    public string? TurnId { get; private set; }
    public bool Starting { get; private set; }
    public bool Busy => Starting || TurnId != null;
    public void SelectThread(string? id) { ThreadId = id; TurnId = null; Starting = false; finished.Clear(); }
    public void Begin() { if (Busy) throw new InvalidOperationException(UiText.Get("ATurnIsAlreadyRunning")); Starting = true; }
    public void Acknowledge(string id, string status)
    {
        Starting = false;
        if (!finished.Contains(id) && status == "inProgress") TurnId = id;
    }
    public void Started(string thread, string id) { if (ThreadId == thread && !finished.Contains(id)) TurnId = id; }
    public void Completed(string thread, string id)
    {
        if (ThreadId != thread) return;
        finished.Add(id);
        if (finished.Count > 1000) { finished.Clear(); finished.Add(id); }
        if (TurnId == id) TurnId = null;
    }
    public void FailedToStart() { Starting = false; }
    public void Disconnect() { TurnId = null; Starting = false; }
}
