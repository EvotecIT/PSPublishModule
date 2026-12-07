namespace PowerForge.Generated.Runtime
{
    using System;
    using System.Collections.Generic;
    using System.Management.Automation;
    using System.Management.Automation.Language;
    using System.Reflection;
    using System.Runtime.CompilerServices;

    public sealed partial class PowerShellNativeFunctionContext
    {
        private static readonly ConditionalWeakTable<PSModuleInfo, NativePredicateCache> PredicateCaches = new();
        private static readonly ConditionalWeakTable<PSModuleInfo, NativeScriptBlockTemplates> ScriptBlockTemplates = new();

        private sealed class NativePredicateCache
        {
            internal readonly Dictionary<Tuple<string, int, int, MethodInfo?, MethodInfo?, MethodInfo?, MethodInfo?>, ScriptBlock> Bodies = new();
        }

        private sealed class NativeScriptBlockTemplates
        {
            internal readonly Dictionary<(string File, long Source, int StartOffset, int EndOffset, PSLanguageMode LanguageMode,
                Action<PowerShellNativeFunctionContext>? Begin, Action<PowerShellNativeFunctionContext>? Process,
                Action<PowerShellNativeFunctionContext>? End, Action<PowerShellNativeFunctionContext>? Clean), ScriptBlock> Bodies = new();
        }

        /// <summary>Retains a switch predicate's constant compiled body within its defining module.</summary>
        /// <remarks>Cache values contain static callbacks and native module binding, never an active invocation context.</remarks>
        public ScriptBlock CreateSwitchPredicate(string sourceDocument, int startOffset, int endOffset,
            Action<PowerShellNativeFunctionContext>? begin, Action<PowerShellNativeFunctionContext>? process,
            Action<PowerShellNativeFunctionContext>? end, Action<PowerShellNativeFunctionContext>? clean = null)
        {
            EnsureActive();
            var module = _session.Module
                ?? throw new NotSupportedException("Compiled switch predicates require a defining PowerShell module.");
            var key = Tuple.Create(sourceDocument, startOffset, endOffset, begin?.Method, process?.Method, end?.Method, clean?.Method);
            var cache = PredicateCaches.GetValue(module, _ => new NativePredicateCache());
            lock (cache.Bodies)
            {
                if (!cache.Bodies.TryGetValue(key, out var body))
                {
                    var file = _contract.DefiningFile.GetValue(FunctionContext) as string ?? string.Empty;
                    body = PowerShellNativeFunctionHost.CreateCompiledScriptBlock(module, sourceDocument, file,
                        startOffset, endOffset, begin, process, end, clean);
                    cache.Bodies.Add(key, body);
                }
                return body;
            }
        }

        /// <summary>Creates a compiled script block in the current defining module without capturing an invocation context.</summary>
        /// <remarks>Each invocation receives its own native parameter and local storage. Free variable reads use PowerShell's dynamic scope.</remarks>
        public ScriptBlock CreateScriptBlock(string sourceDocument, int startOffset, int endOffset,
            Action<PowerShellNativeFunctionContext>? begin,
            Action<PowerShellNativeFunctionContext>? process,
            Action<PowerShellNativeFunctionContext>? end,
            Action<PowerShellNativeFunctionContext>? clean = null,
            bool reuseCompiledTemplate = false)
        {
            EnsureActive();
            var module = _session.Module
                ?? throw new NotSupportedException("Compiled script blocks require a defining PowerShell module.");
            var file = _contract.DefiningFile.GetValue(FunctionContext) as string ?? string.Empty;
            if (!reuseCompiledTemplate)
                return PowerShellNativeFunctionHost.CreateCompiledScriptBlock(module, sourceDocument, file, startOffset, endOffset,
                    begin, process, end, clean);

            var key = (file, GetCommandRegionSourceId(sourceDocument), startOffset, endOffset, _session.LanguageMode, begin, process, end, clean);
            var templates = ScriptBlockTemplates.GetValue(module, static _ => new NativeScriptBlockTemplates());
            ScriptBlock template;
            lock (templates.Bodies)
            {
                if (!templates.Bodies.TryGetValue(key, out template!))
                {
                    template = PowerShellNativeFunctionHost.CreateCompiledScriptBlock(module, sourceDocument, file, startOffset, endOffset,
                        begin, process, end, clean, checkTemplate: true, out var reusable);
                    if (!reusable) return template;
                    templates.Bodies.Add(key, template);
                }
            }
            // Use the engine's fresh clone and native binding for each literal evaluation.
            return module.NewBoundScriptBlock(template);
        }

        /// <summary>Creates a callback value for invocation by the receiving PowerShell host.</summary>
        public ScriptBlock CreateTransportedScriptBlock(string sourceDocument, int startOffset, int endOffset)
        {
            EnsureActive();
            var module = _session.Module ?? throw new NotSupportedException("A transported block requires a defining module.");
            var file = _contract.DefiningFile.GetValue(FunctionContext) as string ?? string.Empty;
            var document = PowerShellNativeFunctionHost.ParseSelectedDocument(sourceDocument, file, startOffset, endOffset);
            if (_moduleTypesOwner is not null)
                PowerShellNativeFunctionHost.AttachModuleTypeMetadata(document, _moduleTypesOwner);
            var expression = document.Find(node => node is ScriptBlockExpressionAst &&
                node.Extent.StartOffset == startOffset && node.Extent.EndOffset == endOffset,
                searchNestedScriptBlocks: true) as ScriptBlockExpressionAst;
            if (expression is null || !RequiresNativeCallbackBody(expression.ScriptBlock))
                throw new ArgumentException("A transported block requires its authored capture or error-handling statements.", nameof(sourceDocument));
            return module.NewBoundScriptBlock(expression.ScriptBlock.GetScriptBlock());
        }

        internal static bool RequiresNativeCallbackBody(ScriptBlockAst body)
            => body.Find(static node => node is UsingExpressionAst or TrapStatementAst or TryStatementAst { Finally: not null },
                searchNestedScriptBlocks: false) is not null;
    }
}
