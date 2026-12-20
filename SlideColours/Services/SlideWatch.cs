namespace SlideColours.Services;

/// <summary>
/// Runs ProPresenter and Proclaim together and presents them as one slide source.
///
/// A clear from one program must not wipe a slide the other is actually showing: Proclaim sits
/// there not On Air for most of a ProPresenter service, and its "nothing showing" event would
/// otherwise fade those lights out. A clear is passed on when no source is currently showing a
/// slide. Repeated clears are dropped so the fallback fade doesn't restart on every poll.
/// </summary>
public sealed class SlideWatch
{
    private const int ProPresenterSource = 0;
    private const int ProclaimSource = 1;

    private readonly bool[] _showing = new bool[2];
    private readonly object _gate = new();
    private bool _clearLatched;

    public ProPresenterClient ProPresenter { get; }
    public ProclaimClient Proclaim { get; }

    public event Action<bool>? ConnectionChanged;
    public event Action<byte[]>? SlideImageReceived;
    public event Action? SlideCleared;

    /// <summary>True when at least one of the two programs is answering.</summary>
    public bool Connected { get; private set; }

    public SlideWatch(ProPresenterClient proPresenter, ProclaimClient proclaim)
    {
        ProPresenter = proPresenter;
        Proclaim = proclaim;

        ProPresenter.ConnectionChanged += _ => NoteConnection();
        Proclaim.ConnectionChanged += _ => NoteConnection();
        ProPresenter.SlideImageReceived += bytes => NoteImage(ProPresenterSource, bytes);
        Proclaim.SlideImageReceived += bytes => NoteImage(ProclaimSource, bytes);
        ProPresenter.SlideCleared += () => NoteClear(ProPresenterSource);
        Proclaim.SlideCleared += () => NoteClear(ProclaimSource);
    }

    /// <summary>Which connected program a Follow slide tooltip should name. Empty when neither is up.</summary>
    public string ConnectedFrom
    {
        get
        {
            bool proPresenter = ProPresenter.Connected;
            bool proclaim = Proclaim.Connected;
            if (proPresenter && proclaim)
                return "ProPresenter and Proclaim";
            if (proPresenter)
                return "ProPresenter";
            if (proclaim)
                return "Proclaim";
            return "";
        }
    }

    internal void NoteConnection()
    {
        // A dropped connection keeps the last colour, the same way ProPresenter already did on its
        // own. Forgetting that it was showing lets the other program's clear through afterwards.
        lock (_gate)
        {
            if (!ProPresenter.Connected)
                _showing[ProPresenterSource] = false;
            if (!Proclaim.Connected)
                _showing[ProclaimSource] = false;
            Connected = ProPresenter.Connected || Proclaim.Connected;
        }
        ConnectionChanged?.Invoke(Connected);
    }

    internal void NoteImage(int source, byte[] bytes)
    {
        lock (_gate)
        {
            _showing[source] = true;
            _clearLatched = false;
        }
        SlideImageReceived?.Invoke(bytes);
    }

    internal void NoteClear(int source)
    {
        bool forward;
        lock (_gate)
        {
            bool wasShowing = _showing[source];
            _showing[source] = false;
            bool otherShowing = false;
            for (int i = 0; i < _showing.Length; i++)
                if (i != source && _showing[i])
                    otherShowing = true;

            forward = !otherShowing && (wasShowing || !_clearLatched);
            if (forward)
                _clearLatched = true;
        }
        if (forward)
            SlideCleared?.Invoke();
    }
}
