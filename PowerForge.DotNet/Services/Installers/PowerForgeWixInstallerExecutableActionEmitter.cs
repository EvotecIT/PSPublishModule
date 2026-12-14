using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace PowerForge;

internal static class PowerForgeWixInstallerExecutableActionEmitter
{
    private static readonly XNamespace WixNamespace = "http://wixtoolset.org/schemas/v4/wxs";

    /// <summary>
    /// Synchronous actions run through WixQuietExec. Asynchronous ones must outlive the installer step, so they keep
    /// the direct executable launch.
    /// </summary>
    internal static bool RunsHidden(PowerForgeInstallerExecutableAction action)
        => action.Return.Trim() is "check" or "ignore";

    internal static bool RequiresUtilExtension(PowerForgeInstallerDefinition definition)
        => definition.ExecutableActions.Any(RunsHidden);

    private static string BuildQuietCommandLine(PowerForgeInstallerExecutableAction action)
        => "\"[#" + action.FileRef + "]\" " + action.Arguments;

    internal static IEnumerable<XElement> EmitActions(PowerForgeInstallerDefinition definition)
    {
        if (definition.ExecutableActions.Count == 0)
            yield break;

        var sequence = new XElement(WixNamespace + "InstallExecuteSequence");
        foreach (var action in definition.ExecutableActions)
        {
            var setDataId = action.Id + ".SetData";
            var quiet = RunsHidden(action);
            yield return new XElement(
                WixNamespace + "CustomAction",
                new XAttribute("Id", setDataId),
                new XAttribute("Property", action.Id),
                new XAttribute("Value", quiet ? BuildQuietCommandLine(action) : action.Arguments),
                new XAttribute("Execute", "immediate"));

            // WixQuietExec starts the process without a console window and copies its output into the MSI log.
            // Arguments are formatted while the action is scheduled, before the deferred session exists.
            var customAction = quiet
                ? new XElement(
                    WixNamespace + "CustomAction",
                    new XAttribute("Id", action.Id),
                    new XAttribute("BinaryRef", "Wix4UtilCA_$(sys.BUILDARCHSHORT)"),
                    new XAttribute("DllEntry", "WixQuietExec"),
                    new XAttribute("Execute", action.Execution.ToString().ToLowerInvariant()),
                    new XAttribute("Return", action.Return.Trim()))
                : new XElement(
                    WixNamespace + "CustomAction",
                    new XAttribute("Id", action.Id),
                    new XAttribute("FileRef", action.FileRef),
                    new XAttribute("ExeCommand", "[" + action.Id + "]"),
                    new XAttribute("Execute", action.Execution.ToString().ToLowerInvariant()),
                    new XAttribute("Return", action.Return.Trim()));
            if (action.ImpersonateNo)
                customAction.Add(new XAttribute("Impersonate", "no"));
            if (action.HideTarget)
                customAction.Add(new XAttribute("HideTarget", "yes"));
            yield return customAction;

            if (!string.IsNullOrWhiteSpace(action.Before))
            {
                sequence.Add(
                    CreateSequenceRow(setDataId, before: action.Id, after: null, action.Condition),
                    CreateSequenceRow(action.Id, before: action.Before!, after: null, action.Condition));
            }
            else
            {
                var after = string.IsNullOrWhiteSpace(action.After) ? "InstallFiles" : action.After!;
                sequence.Add(
                    CreateSequenceRow(setDataId, before: null, after: after, action.Condition),
                    CreateSequenceRow(action.Id, before: null, after: setDataId, action.Condition));
            }
        }

        if (sequence.HasElements)
            yield return sequence;
    }

    private static XElement CreateSequenceRow(string action, string? before, string? after, string condition)
    {
        var element = new XElement(
            WixNamespace + "Custom",
            new XAttribute("Action", action),
            new XAttribute("Condition", string.IsNullOrWhiteSpace(condition) ? "1" : condition));
        if (!string.IsNullOrWhiteSpace(before))
            element.Add(new XAttribute("Before", before!));
        else
            element.Add(new XAttribute("After", string.IsNullOrWhiteSpace(after) ? "InstallFiles" : after!));
        return element;
    }
}
