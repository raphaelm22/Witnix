using Witnix.App.Localization;
using Witnix.Core.Settings;

namespace Witnix.App.ViewModels;

/// What the options for the text written during a meeting are said to do, the same in the
/// settings and over the button that turns it on.
static class LiveTexts
{
    /// Whether the final text is the light engine's. `hasGpu` null: not known yet, and the
    /// answer is null when it hangs on that.
    public static bool? FinalIsLight(TranscriptionEngine choice, string? language, bool? hasGpu)
    {
        bool With(bool gpu) => LightEngine.Resolve(choice, gpu, language) == TranscriptionEngine.Light;
        return hasGpu is { } known ? With(known) : With(false) == With(true) ? With(true) : null;
    }

    public static string Draft(bool? finalIsLight) => Tr.Get(finalIsLight switch
    {
        true => "settings.live.draft.about.ready",
        false => "settings.live.draft.about.redone",
        null => "settings.live.draft.about.unknown",
    });
}
