namespace EyePop;

/// <summary>A photo or media to run, with its options. Make one with the factories of <see cref="Photo"/> and <see cref="Media"/>.</summary>
public abstract record Source : SourceOptions
{
    private protected Source()
    {
    }
}
