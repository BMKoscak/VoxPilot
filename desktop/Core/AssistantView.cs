namespace VoxPilot.Core;

public enum AssistantPhase
{
    /// <summary>Starting, or downloading a speech model.</summary>
    Preparing,
    /// <summary>Waiting for the wake phrase.</summary>
    Sleeping,
    /// <summary>The microphone is closed.</summary>
    MicOff,
    /// <summary>Awake, nobody is talking.</summary>
    Listening,
    /// <summary>Someone is talking.</summary>
    Hearing,
    /// <summary>Recognising and acting.</summary>
    Working,
    Done,
    /// <summary>Understood the words, but there is nothing to do with them.</summary>
    NotUnderstood,
    /// <summary>Something needs the user: no microphone, blocked input, engine error.</summary>
    Problem,
}

/// <summary>Everything the pill shows. Messages are English; the window translates them.</summary>
public sealed record AssistantView(
    AssistantPhase Phase,
    string Heard = "",
    string Message = "",
    bool CanUndo = false,
    int Percent = 0);
