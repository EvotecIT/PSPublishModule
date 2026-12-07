namespace PowerForge.Generated.Runtime
{
    using System;
    using System.Management.Automation;
    using System.Management.Automation.Language;
    using System.Reflection;

    public static partial class PowerShellNativeFunctionHost
    {
        /// <summary>Prepares only compiler-owned declaration stubs while retaining native lazy parameter metadata.</summary>
        /// <remarks>Authored bodies are rejected. The caller supplies stateless compiled callbacks before export.</remarks>
        public static ScriptBlock CreateOwnedDeclaration(PSModuleInfo module, string name, string parameterDeclaration,
            string[] localNames, string[] localTypeDeclarations,
            Action<PowerShellNativeFunctionContext>? begin, Action<PowerShellNativeFunctionContext>? process,
            Action<PowerShellNativeFunctionContext>? end)
        {
            if (module == null) throw new ArgumentNullException(nameof(module));
            return CreateOwnedDeclaration(module.SessionState, name, parameterDeclaration, localNames, localTypeDeclarations, begin, process, end);
        }

        /// <summary>Prepares a compiler-owned function frame with qualified lexical type declarations.</summary>
        public static ScriptBlock CreateOwnedDeclaration(PSModuleInfo module, string name, string parameterDeclaration,
            string[] localNames, string[] localTypeDeclarations,
            Action<PowerShellNativeFunctionContext>? begin, Action<PowerShellNativeFunctionContext>? process,
            Action<PowerShellNativeFunctionContext>? end, string[] functionTypeDeclarations)
            => CreateOwnedDeclaration(module, name, parameterDeclaration, localNames, localTypeDeclarations,
                begin, process, end, functionTypeDeclarations, null);

        /// <summary>Retains SDK dynamic discovery beside the exact generated executable-clause stubs.</summary>
        public static ScriptBlock CreateOwnedDeclaration(PSModuleInfo module, string name, string parameterDeclaration,
            string[] localNames, string[] localTypeDeclarations,
            Action<PowerShellNativeFunctionContext>? begin, Action<PowerShellNativeFunctionContext>? process,
            Action<PowerShellNativeFunctionContext>? end, string[] functionTypeDeclarations, string? dynamicParameterDeclaration)
        {
            if (module == null) throw new ArgumentNullException(nameof(module));
            return CreateOwnedDeclaration(module.SessionState, name, parameterDeclaration, localNames, localTypeDeclarations,
                begin, process, end, functionTypeDeclarations, dynamicParameterDeclaration);
        }

        /// <summary>Prepares an executable's compiler-owned declaration without creating parameter attributes during registration.</summary>
        public static ScriptBlock CreateOwnedDeclaration(SessionState sessionState, string name, string parameterDeclaration,
            string[] localNames, string[] localTypeDeclarations,
            Action<PowerShellNativeFunctionContext>? begin, Action<PowerShellNativeFunctionContext>? process,
            Action<PowerShellNativeFunctionContext>? end)
            => CreateOwnedDeclaration(sessionState, name, parameterDeclaration, localNames, localTypeDeclarations, begin, process, end, Array.Empty<string>());

        /// <summary>Retains lexical type identities in the executable function's exact declaration stub.</summary>
        public static ScriptBlock CreateOwnedDeclaration(SessionState sessionState, string name, string parameterDeclaration,
            string[] localNames, string[] localTypeDeclarations,
            Action<PowerShellNativeFunctionContext>? begin, Action<PowerShellNativeFunctionContext>? process,
            Action<PowerShellNativeFunctionContext>? end, string[] functionTypeDeclarations)
            => CreateOwnedDeclaration(sessionState, name, parameterDeclaration, localNames, localTypeDeclarations,
                begin, process, end, functionTypeDeclarations, null);

        /// <summary>Prepares compiled clauses while preserving native binding-time dynamic discovery.</summary>
        public static ScriptBlock CreateOwnedDeclaration(SessionState sessionState, string name, string parameterDeclaration,
            string[] localNames, string[] localTypeDeclarations,
            Action<PowerShellNativeFunctionContext>? begin, Action<PowerShellNativeFunctionContext>? process,
            Action<PowerShellNativeFunctionContext>? end, string[] functionTypeDeclarations, string? dynamicParameterDeclaration)
        {
            ValidateOwnedDeclarationIdentity(sessionState, name);
            if (localNames == null) throw new ArgumentNullException(nameof(localNames));
            if (localTypeDeclarations == null) throw new ArgumentNullException(nameof(localTypeDeclarations));
            if (functionTypeDeclarations == null) throw new ArgumentNullException(nameof(functionTypeDeclarations));
            var function = FindOwnedDeclaration(sessionState, name);
            if (IsProtectedDeclaration(function))
                return function!.ScriptBlock;
            var expected = CreateDeclarationSource(parameterDeclaration, null, localNames,
                begin != null, process != null, end != null, false, localTypeDeclarations, functionTypeDeclarations, dynamicParameterDeclaration);
            return InstallOwnedDeclaration(function, name, "{\n" + expected.Replace("\r\n", "\n") + "\n}",
                null, functionTypeDeclarations.Length != 0, begin, process, end);
        }

        /// <summary>Prepares a native module function from the declaration already validated by the source generator.</summary>
        internal static ScriptBlock CreatePreparedDeclaration(PSModuleInfo module, string name, string expectedBody,
            string? unoptimizedSource, bool hasFunctionTypes, Action<PowerShellNativeFunctionContext>? begin,
            Action<PowerShellNativeFunctionContext>? process, Action<PowerShellNativeFunctionContext>? end)
        {
            if (module == null) throw new ArgumentNullException(nameof(module));
            return CreatePreparedDeclaration(module.SessionState, name, expectedBody, unoptimizedSource, hasFunctionTypes, begin, process, end);
        }

        /// <summary>Checks the native declaration against the generated stub without rebuilding and parsing its metadata.</summary>
        internal static ScriptBlock CreatePreparedDeclaration(SessionState sessionState, string name, string expectedBody,
            string? unoptimizedSource, bool hasFunctionTypes, Action<PowerShellNativeFunctionContext>? begin,
            Action<PowerShellNativeFunctionContext>? process, Action<PowerShellNativeFunctionContext>? end)
        {
            ValidateOwnedDeclarationIdentity(sessionState, name);
            var function = FindOwnedDeclaration(sessionState, name);
            if (IsProtectedDeclaration(function))
                return function!.ScriptBlock;
            return InstallOwnedDeclaration(function, name, expectedBody, unoptimizedSource, hasFunctionTypes, begin, process, end);
        }

        private static void ValidateOwnedDeclarationIdentity(SessionState sessionState, string name)
        {
            if (sessionState == null) throw new ArgumentNullException(nameof(sessionState));
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("A function name is required.", nameof(name));
        }

        private static FunctionInfo? FindOwnedDeclaration(SessionState sessionState, string name)
        {
            var contract = NativeContract.Shared;
            var session = contract.NativeSessionState.GetValue(sessionState, null)!;
            return (FunctionInfo?)Invoke(contract.GetFunction, session, new object[] { name });
        }

        // A rejected declaration leaves its protected predecessor in place. Installation also skips it.
        private static bool IsProtectedDeclaration(FunctionInfo? function)
            => function != null && (function.Options & (ScopedItemOptions.ReadOnly | ScopedItemOptions.Constant)) != 0;

        private static ScriptBlock InstallOwnedDeclaration(FunctionInfo? function, string name, string expectedBody,
            string? unoptimizedSource, bool hasFunctionTypes, Action<PowerShellNativeFunctionContext>? begin,
            Action<PowerShellNativeFunctionContext>? process, Action<PowerShellNativeFunctionContext>? end)
        {
            if (function?.ScriptBlock.Ast is not FunctionDefinitionAst declaration ||
                !string.Equals(declaration.Body.Extent.Text.Replace("\r\n", "\n"), expectedBody, StringComparison.Ordinal))
                throw new ArgumentException("Only the exact compiler-owned declaration stub can retain shared native metadata.", nameof(name));
            var script = function.ScriptBlock;
            if (unoptimizedSource is not null)
            {
                // Keep the declared stub compatible with sessions that still have a previous generated assembly loaded.
                var replacement = CreateDeclarationStub(declaration, unoptimizedSource, declaration.Extent.File);
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var sessionProperty = typeof(ScriptBlock).GetProperty("SessionStateInternal", flags)
                    ?? throw new NotSupportedException("PowerShell's declaration script session is unavailable.");
                var languageProperty = typeof(ScriptBlock).GetProperty("LanguageMode", flags)
                    ?? throw new NotSupportedException("PowerShell's declaration language mode is unavailable.");
                sessionProperty.SetValue(replacement, sessionProperty.GetValue(script, null), null);
                languageProperty.SetValue(replacement, languageProperty.GetValue(script, null), null);
                RegisterModuleTypeOwner(replacement, FindModuleTypeOwner(script));
                script = replacement;
            }
            return InstallLazyCompiledClauses(script, begin, process, end, hasFunctionTypes);
        }
    }
}
