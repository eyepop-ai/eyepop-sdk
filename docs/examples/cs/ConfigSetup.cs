namespace EyePop.Examples;

public static class ConfigSetup
{
    public abstract record Result
    {
        private Result() { }

        public sealed record Ok(Config Config) : Result;

        public sealed record MissingKey : Result;

        public sealed record Invalid(EyePopException Error) : Result;
    }

    /// <summary>Config decides whether a key is needed: every environment with an auth URL needs one, local needs none.</summary>
    public static Result Load(IReadOnlyDictionary<string, string> environment)
    {
        try
        {
            return new Result.Ok(Config.FromEnvironment(environment));
        }
        catch (EyePopException e)
        {
            // The key is the problem only if the configuration is otherwise sound, so retry with a key present.
            var withKey = new Dictionary<string, string>(environment) { ["EYEPOP_API_KEY"] = "placeholder" };
            try
            {
                Config.FromEnvironment(withKey);
                return new Result.MissingKey();
            }
            catch (EyePopException)
            {
                return new Result.Invalid(e);
            }
        }
    }
}
