namespace SlideColours.Models;

/// <summary>
/// Parts of a settings file that can be loaded on their own. Window position is never imported:
/// it belongs to the screen this copy of the app is sitting on.
/// </summary>
[Flags]
public enum SettingsSections
{
    None = 0,
    Lights = 1 << 0,
    Groups = 1 << 1,
    Scenes = 1 << 2,
    Output = 1 << 3,
    Colour = 1 << 4,
    Startup = 1 << 5,
    Screen = 1 << 6,
    Audio = 1 << 7,
    ProPresenter = 1 << 8,
    Proclaim = 1 << 9,
    Midi = 1 << 10,
    Remote = 1 << 11,
    Updates = 1 << 12,
    All = Lights | Groups | Scenes | Output | Colour | Startup | Screen | Audio
        | ProPresenter | Proclaim | Midi | Remote | Updates,
}
