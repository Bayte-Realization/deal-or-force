using System;

static class Program
{
    static void Main(string[] args)
    {
        // The whole default run, past a suite that fails: one red suite must not hide the state of the rest.
        if (args.Length == 1 && args[0] == "--keep-going")
        {
            Environment.ExitCode = SuiteRegistry.RunDefault(keepGoing: true) == 0 ? 0 : 1;
            return;
        }
        if (SuiteRegistry.TryDispatch(args)) return;
        SuiteRegistry.RunDefault();
    }
}
