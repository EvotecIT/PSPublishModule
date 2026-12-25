using System.Runtime.CompilerServices;

namespace PowerForge.Generated.Runtime
{
    /// <summary>What a statement does when a function it calls fails before producing its return value.</summary>
    internal enum PowerShellStrictMissingResult
    {
        /// <summary>The statement needs the value, so the script stops.</summary>
        Stop,
        /// <summary>The statement continues without the value.</summary>
        Accept,
        /// <summary>The statement returns the value, so its own caller decides.</summary>
        Propagate
    }

    /// <summary>
    /// Decides whether a failed statement in a standalone executable is reported and followed by the next statement.
    /// </summary>
    internal static class PowerShellStrictStatementErrors
    {
        private static readonly ConditionalWeakTable<Exception, object> Terminating = new();
        private static readonly object Marker = new();

        /// <summary>
        /// The number of try or catch bodies that enclose the current statement, including those in calling functions.
        /// PowerShell resumes after a failed statement only when there are none.
        /// </summary>
#pragma warning disable CS0649 // A script without a try statement only reads the depth.
        [ThreadStatic]
        internal static int TryDepth;
#pragma warning restore CS0649

        /// <summary>Marks an authored throw, which ends the script unless a catch handles it.</summary>
        internal static TException Terminate<TException>(TException error) where TException : Exception
        {
            if (error is not null) Terminating.GetValue(error, static _ => Marker);
            return error!;
        }

        internal static bool IsTerminating(Exception error) => Terminating.TryGetValue(error, out _);

        /// <summary>
        /// Runs as an exception filter, before inner finally blocks. The caller therefore supplies the depth it was entered with.
        /// </summary>
        internal static bool CanResume(Exception error, int tryDepth, bool canContinue, PowerShellStrictMissingResult missingResult)
        {
            if (tryDepth > 0 || error is OperationCanceledException || IsTerminating(error)) return false;
            if (error is PowerShellStrictMissingResultException)
            {
                if (missingResult == PowerShellStrictMissingResult.Stop) Terminate(error);
                return missingResult == PowerShellStrictMissingResult.Accept;
            }
            if (!canContinue) Terminate(error);
            return canContinue;
        }

        internal static void Report(Exception error)
        {
            // A missing result follows an error that the called function has already reported.
            if (error is PowerShellStrictMissingResultException) return;
            if (error is PowerShellScriptCommandError command) command.Report();
            else Console.Error.WriteLine(error.Message);
        }
    }

    /// <summary>Leaves a value-returning function whose return expression failed and was reported.</summary>
    internal sealed class PowerShellStrictMissingResultException : Exception
    {
        internal PowerShellStrictMissingResultException()
            : base("The script stopped because it needs a value from a function that failed.")
        {
        }
    }
}
