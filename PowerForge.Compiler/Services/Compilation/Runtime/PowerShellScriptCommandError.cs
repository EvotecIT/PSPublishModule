namespace PowerForge.Generated.Runtime
{
    /// <summary>Represents a statement error from a command lowered into a standalone executable.</summary>
    internal sealed class PowerShellScriptCommandError : Exception
    {
        private readonly string _diagnostic;

        internal PowerShellScriptCommandError(string message, string diagnostic, int sourceLine, Exception inner)
            : base(message, inner)
        {
            _diagnostic = diagnostic;
            SourceLine = sourceLine;
        }

        internal int SourceLine { get; }

        internal static Exception FromMessage(string message, int line)
            => new PowerShellScriptCommandError(message, message + Environment.NewLine, line, new Exception(message));

        internal static DateTime SubtractDays(DateTime value, int days, int line)
        {
            try { return value.AddDays(-(double)days); }
            catch (ArgumentOutOfRangeException error)
            {
                var message = $"Exception calling \"AddDays\" with \"1\" argument(s): \"{error.Message}\"";
                throw new PowerShellScriptCommandError(message, message + Environment.NewLine, line, error);
            }
        }

        internal void Report() => Console.Error.Write(_diagnostic);
    }
}
