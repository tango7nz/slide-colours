using SlideColours.Models;
using WpfColor = System.Windows.Media.Color;

namespace SlideColours.Services;

public partial class LightingEngine
{
    /// <summary>
    /// Fixtures the patch test is walking, one at a time. Empty when no test is running. These are
    /// the caller's own <see cref="Fixture"/> objects, so the rig editor can test an edited channel
    /// before it's been saved.
    /// </summary>
    private List<Fixture> _testSequence = new();
    private DateTime _testStart;
    private Fixture? _testCurrent;
    private double _testR, _testG, _testB;

    /// <summary>
    /// Address search holds the last colour (white) instead of advancing, and lights the candidate
    /// at full level so a lowered master doesn't hide a fixture. The timed walk used by Test lights
    /// and Flash leaves both off.
    /// </summary>
    private bool _testHoldWhite;
    private bool _testFullLevel;

    /// <summary>Bumped by each <see cref="RunAddressProbe"/> so a late colour event can be ignored.</summary>
    private int _testToken;
    private int _testColourStep = -1;

    /// <summary>Engine-thread copies of the probe state, so events are raised outside the lock.</summary>
    private bool _probeNotified;
    private int _colourNotified = -1;
    private int _tokenNotified;

    /// <summary>How long each fixture is lit for, split evenly between the four test colours.</summary>
    private const double TestSecondsPerFixture = 2.0;

    /// <summary>
    /// Red, green, blue then white. Stepping through the primaries proves the channels are in the
    /// right order — a fixture patched one channel out shows the wrong colours, which a plain white
    /// flash would hide.
    /// </summary>
    private static readonly WpfColor[] TestColours =
    {
        WpfColor.FromRgb(255, 0, 0),
        WpfColor.FromRgb(0, 255, 0),
        WpfColor.FromRgb(0, 0, 255),
        WpfColor.FromRgb(255, 255, 255),
    };

    /// <summary>
    /// Lights the given fixtures one at a time — red, green, blue, white — so you can see which
    /// light is which and that its channels are in the right order. Every other fixture is held
    /// dark for the duration, and it transmits even when the output toggle is off.
    ///
    /// Pass a single fixture to identify one light; pass the whole rig to walk it.
    /// </summary>
    public void RunPatchTest(IEnumerable<Fixture> fixtures)
    {
        var sequence = fixtures.ToList();
        lock (_sync)
        {
            _testSequence = sequence;
            _testStart = DateTime.UtcNow;
            _testHoldWhite = false;
            _testFullLevel = false;
        }
    }

    /// <summary>
    /// Lights one candidate address at full brightness: red, green, blue, then holds white until
    /// the next probe or <see cref="StopPatchTest"/>. Every other channel stays dark, and it
    /// transmits even when output is off. The returned token is echoed by
    /// <see cref="AddressProbeColourChanged"/>, so a colour event still in flight from the previous
    /// candidate can be dropped.
    /// </summary>
    public int RunAddressProbe(Fixture fixture)
    {
        lock (_sync)
        {
            _testSequence = new List<Fixture> { fixture };
            _testStart = DateTime.UtcNow;
            _testHoldWhite = true;
            _testFullLevel = true;
            return ++_testToken;
        }
    }

    public void StopPatchTest()
    {
        lock (_sync)
        {
            _testSequence = new List<Fixture>();
            _testHoldWhite = false;
            _testFullLevel = false;
            _testColourStep = -1;
        }
    }

    public bool TestRunning
    {
        get { lock (_sync) return _testSequence.Count > 0; }
    }

    /// <summary>
    /// Fired as the timed patch test moves to the next fixture; null when it finishes or is stopped.
    /// An address probe clears this rather than reporting its temporary candidate, so the settings
    /// window doesn't label that candidate as one of the saved lights.
    /// </summary>
    public event Action<Fixture?>? TestFixtureChanged;

    /// <summary>
    /// Address-probe colour. The first value is the token from <see cref="RunAddressProbe"/>;
    /// the second is the step: 0 red, 1 green, 2 blue, 3 white. Raised on the engine thread.
    /// </summary>
    public event Action<int, int>? AddressProbeColourChanged;

    /// <summary>
    /// Works out which fixture the patch test should be lighting, and in which colour. Returns null
    /// when no test is running or the sequence has finished. Caller must hold <see cref="_sync"/>.
    /// </summary>
    private Fixture? AdvanceTestLocked(DateTime now)
    {
        if (_testSequence.Count == 0)
        {
            _testColourStep = -1;
            return null;
        }

        double elapsed = (now - _testStart).TotalSeconds;
        int index = (int)(elapsed / TestSecondsPerFixture);
        if (index >= _testSequence.Count)
        {
            // Address search stays on white until the operator answers. The timed walk ends.
            if (_testHoldWhite)
            {
                ApplyTestColour(TestColours.Length - 1);
                return _testSequence[^1];
            }

            _testSequence = new List<Fixture>();
            _testHoldWhite = false;
            _testFullLevel = false;
            _testColourStep = -1;
            return null;
        }

        // Snap between the four colours rather than fading — crisp steps are much easier to read
        // off a stage than a slow crossfade.
        double within = elapsed - index * TestSecondsPerFixture;
        int step = Math.Clamp(
            (int)(within / (TestSecondsPerFixture / TestColours.Length)), 0, TestColours.Length - 1);
        ApplyTestColour(step);

        return _testSequence[index];
    }

    private void ApplyTestColour(int step)
    {
        var colour = TestColours[step];
        _testR = colour.R;
        _testG = colour.G;
        _testB = colour.B;
        _testColourStep = step;
    }

    /// <summary>
    /// Raises patch-test and address-probe events outside the lock. Called from the DMX loop
    /// after the frame's test fixture has been chosen.
    /// </summary>
    private void NotifyTestProgress(Fixture? testFixture, bool probe, int probeToken, int colourStep)
    {
        if (probe)
        {
            // Drop any "Lighting: …" label. The candidate isn't a saved fixture.
            if (!_probeNotified)
                TestFixtureChanged?.Invoke(null);
        }
        else if (!ReferenceEquals(testFixture, _testCurrent) || _probeNotified)
        {
            TestFixtureChanged?.Invoke(testFixture);
        }

        _probeNotified = probe;
        _testCurrent = testFixture;

        if (probe && (probeToken != _tokenNotified || colourStep != _colourNotified))
        {
            _tokenNotified = probeToken;
            _colourNotified = colourStep;
            if (colourStep >= 0)
                AddressProbeColourChanged?.Invoke(probeToken, colourStep);
        }
    }
}
