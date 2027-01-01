// A write can finish after the player makes another edit. Only mark the
// captured revision as saved. Autosaves also track unedited time in flight.
internal sealed class ScenarioChanges
{
    internal int Revision { get; private set; }
    private int saved, automatic;
    private double autoEpoch;

    internal bool Unsaved => Revision != saved;
    internal void Modified() => Revision++;

    internal bool NeedsAutosave(double epoch) => autoEpoch != epoch || automatic != Revision;
    internal void RetryAutosave() => automatic = -1;

    internal void Saved(int revision, double epoch)
    {
        saved = revision;
        Autosaved(revision, epoch);
    }

    internal void Autosaved(int revision, double epoch)
    {
        automatic = revision;
        autoEpoch = epoch;
    }
}
