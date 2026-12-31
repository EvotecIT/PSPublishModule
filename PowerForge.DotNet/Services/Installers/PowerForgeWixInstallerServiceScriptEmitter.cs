using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace PowerForge;

internal static partial class PowerForgeWixInstallerServiceScriptEmitter
{
    private static readonly XNamespace WixNamespace = "http://wixtoolset.org/schemas/v4/wxs";

    internal static bool RequiresUtilExtension(PowerForgeInstallerDefinition definition)
        => definition.Components
            .OfType<PowerForgeInstallerServiceComponent>()
            .Any(service => service.ScriptInstall is not null);

    internal static IEnumerable<XElement> EmitScriptInstallActions(PowerForgeInstallerDefinition definition)
    {
        var actions = new List<XElement>();
        var sequence = new XElement(WixNamespace + "InstallExecuteSequence");
        var upgradePreparationActions = new List<UpgradePreparationAction>();
        foreach (var service in definition.Components.OfType<PowerForgeInstallerServiceComponent>())
        {
            if (service.ScriptInstall is null)
                continue;

            EmitServiceActions(service, actions, sequence, upgradePreparationActions);
        }

        AddUpgradePreparationSequenceRows(
            sequence,
            upgradePreparationActions,
            definition.Product.MajorUpgradeSchedule,
            definition.Components.OfType<PowerForgeInstallerServiceComponent>().Any(service => service.ScriptInstall is { SuppressServiceControl: false }));

        foreach (var action in actions)
            yield return action;
        if (sequence.HasElements)
            yield return sequence;
    }

    internal static IEnumerable<string> GetGeneratedActionIds(PowerForgeInstallerServiceComponent service)
    {
        if (service.ScriptInstall is null)
            yield break;

        var ids = BuildIds(service.Id);
        yield return ids.BackupImagePathId;
        yield return ids.SetBackupCommandId;
        yield return ids.RollbackImagePathId;
        yield return ids.SetRollbackCommandId;
        yield return ids.CleanupImagePathId;
        yield return ids.SetCleanupCommandId;
        yield return ids.SetStopServiceId;
        yield return ids.StopServiceId;
        yield return ids.InstallServiceId;
        yield return ids.SetInstallStandardId;
        yield return ids.SetInstallUpgradeId;
        yield return ids.UninstallServiceId;
        yield return ids.SetUninstallServiceId;
        if (service.ScriptInstall.BackupExistingImagePath && service.ScriptInstall.StopServiceForUpgrade)
        {
            foreach (var id in GetStateActionIds(ids)) yield return id;
        }
    }

    private static void EmitServiceActions(
        PowerForgeInstallerServiceComponent service,
        ICollection<XElement> actions,
        XElement sequence,
        ICollection<UpgradePreparationAction> upgradePreparationActions)
    {
        var script = service.ScriptInstall!;
        var ids = BuildIds(service.Id);
        var resolvedBackupPath = ResolveBackupPath(service, script);
        bool hasUninstallCommand = !string.IsNullOrWhiteSpace(script.UninstallCommand);
        string? serviceExistsProperty = string.IsNullOrWhiteSpace(script.UpgradeCommand) && !hasUninstallCommand && !script.BackupExistingImagePath
            ? null
            : ids.ServiceExistsPropertyId;
        var existingServiceUpgradeSignal = !string.IsNullOrWhiteSpace(serviceExistsProperty) &&
                                           CanUseExistingServiceUpgradeSignal(service)
            ? serviceExistsProperty
            : null;
        var upgradeSignal = string.IsNullOrWhiteSpace(existingServiceUpgradeSignal)
            ? "WIX_UPGRADE_DETECTED"
            : "WIX_UPGRADE_DETECTED OR " + existingServiceUpgradeSignal;
        var upgradeCondition = CombineConditions(script.Condition, upgradeSignal, "NOT REMOVE=\"ALL\"");
        var standardCondition = string.IsNullOrWhiteSpace(script.UpgradeCommand)
            ? script.Condition
            : CombineConditions(script.Condition, "NOT (" + upgradeSignal + ")", "NOT REMOVE=\"ALL\"");
        string uninstallCondition = !hasUninstallCommand || string.IsNullOrWhiteSpace(serviceExistsProperty)
            ? script.UninstallCondition
            : CombineConditions(script.UninstallCondition, serviceExistsProperty!);

        if (!string.IsNullOrWhiteSpace(serviceExistsProperty))
        {
            actions.Add(CreateExistingServiceSearch(serviceExistsProperty!, service));
        }

        if (script.BackupExistingImagePath)
        {
            actions.Add(CreateSetInstallCommand(
                ids.SetBackupCommandId,
                ids.BackupImagePathId,
                BuildBackupCommand(service, resolvedBackupPath)));
            actions.Add(CreateQuietExecAction(ids.BackupImagePathId, execute: "deferred", hideTarget: true));
            actions.Add(CreateSetInstallCommand(
                ids.SetRollbackCommandId,
                ids.RollbackImagePathId,
                BuildRollbackCommand(service, resolvedBackupPath)));
            actions.Add(CreateQuietExecAction(ids.RollbackImagePathId, execute: "rollback", hideTarget: true));
            actions.Add(CreateSetInstallCommand(
                ids.SetCleanupCommandId,
                ids.CleanupImagePathId,
                BuildCleanupCommand(service, resolvedBackupPath)));
            actions.Add(CreateQuietExecAction(ids.CleanupImagePathId, execute: "commit", hideTarget: true));
        }

        if (script.StopServiceForUpgrade)
        {
            // Only the protected-backup path guarantees an in-script preparation anchor.
            // Legacy no-backup definitions may run before InstallInitialize.
            actions.Add(CreateQuietExecAction(ids.StopServiceId, execute: script.BackupExistingImagePath ? "deferred" : "immediate", hideTarget: script.BackupExistingImagePath));
            actions.Add(CreateSetInstallCommand(ids.SetStopServiceId, script.BackupExistingImagePath ? ids.StopServiceId : "WixQuietExecCmdLine", BuildStopCommand(service, script)));
        }

        actions.Add(CreateQuietExecAction(ids.InstallServiceId, execute: "deferred", hideTarget: true));

        if (!string.IsNullOrWhiteSpace(script.UpgradeCommand))
        {
            actions.Add(CreateSetInstallCommand(ids.SetInstallUpgradeId, ids.InstallServiceId, script.UpgradeCommand!));
        }

        if (hasUninstallCommand)
        {
            actions.Add(CreateQuietExecAction(ids.UninstallServiceId, execute: "deferred", hideTarget: true));
            actions.Add(CreateSetInstallCommand(ids.SetUninstallServiceId, ids.UninstallServiceId, script.UninstallCommand!));
        }

        actions.Add(CreateSetInstallCommand(ids.SetInstallStandardId, ids.InstallServiceId, script.Command));
        AddSequenceRows(
            sequence,
            ids,
            script,
            standardCondition,
            upgradeCondition,
            uninstallCondition,
            upgradePreparationActions);
        if (script.BackupExistingImagePath && script.StopServiceForUpgrade)
            // An older MSI can exist after its service was removed. Restore availability
            // only when AppSearch found a registration to preserve, not for a repair/create.
            EmitServiceStateActions(service, ids, resolvedBackupPath, actions, sequence, upgradePreparationActions,
                CombineConditions(upgradeCondition, serviceExistsProperty!),
                CombineConditions(script.Condition, "NOT REMOVE=\"ALL\""));
    }

    private static void AddSequenceRows(
        XElement sequence,
        ServiceScriptActionIds ids,
        PowerForgeInstallerServiceScriptInstall script,
        string standardCondition,
        string upgradeCondition,
        string uninstallCondition,
        ICollection<UpgradePreparationAction> upgradePreparationActions)
    {
        if (script.BackupExistingImagePath)
        {
            var backupCondition = CombineConditions(upgradeCondition, ids.ServiceExistsPropertyId);
            upgradePreparationActions.Add(new UpgradePreparationAction(ids.SetBackupCommandId, backupCondition));
            upgradePreparationActions.Add(new UpgradePreparationAction(ids.BackupImagePathId, backupCondition));
            upgradePreparationActions.Add(new UpgradePreparationAction(ids.SetRollbackCommandId, backupCondition));
            upgradePreparationActions.Add(new UpgradePreparationAction(ids.RollbackImagePathId, backupCondition));
        }

        if (script.StopServiceForUpgrade)
        {
            upgradePreparationActions.Add(new UpgradePreparationAction(ids.SetStopServiceId, upgradeCondition));
            upgradePreparationActions.Add(new UpgradePreparationAction(ids.StopServiceId, upgradeCondition));
        }

        if (!string.IsNullOrWhiteSpace(script.UpgradeCommand))
        {
            sequence.Add(new XElement(
                WixNamespace + "Custom",
                new XAttribute("Action", ids.SetInstallUpgradeId),
                new XAttribute("Before", ids.InstallServiceId),
                new XAttribute("Condition", upgradeCondition)));
        }

        if (!string.IsNullOrWhiteSpace(script.UninstallCommand))
        {
            sequence.Add(new XElement(
                WixNamespace + "Custom",
                new XAttribute("Action", ids.SetUninstallServiceId),
                new XAttribute("Before", ids.UninstallServiceId),
                new XAttribute("Condition", uninstallCondition)));
            sequence.Add(new XElement(
                WixNamespace + "Custom",
                new XAttribute("Action", ids.UninstallServiceId),
                new XAttribute("Before", "RemoveFiles"),
                new XAttribute("Condition", uninstallCondition)));
        }

        sequence.Add(new XElement(
            WixNamespace + "Custom",
            new XAttribute("Action", ids.SetInstallStandardId),
            new XAttribute("Before", ids.InstallServiceId),
            new XAttribute("Condition", standardCondition)));
        sequence.Add(new XElement(
            WixNamespace + "Custom",
            new XAttribute("Action", ids.InstallServiceId),
            new XAttribute("Before", script.BackupExistingImagePath ? ids.SetCleanupCommandId : "InstallFinalize"),
            new XAttribute("Condition", script.Condition)));

        if (script.BackupExistingImagePath)
        {
            sequence.Add(new XElement(
                WixNamespace + "Custom",
                new XAttribute("Action", ids.SetCleanupCommandId),
                new XAttribute("Before", ids.CleanupImagePathId),
                new XAttribute("Condition", upgradeCondition)));
            sequence.Add(new XElement(
                WixNamespace + "Custom",
                new XAttribute("Action", ids.CleanupImagePathId),
                new XAttribute("Before", "InstallFinalize"),
                new XAttribute("Condition", upgradeCondition)));
        }
    }

    private static void AddUpgradePreparationSequenceRows(
        XElement sequence,
        IReadOnlyList<UpgradePreparationAction> actions,
        PowerForgeInstallerMajorUpgradeSchedule schedule,
        bool windowsInstallerStopsService)
    {
        if (actions.Count == 0)
            return;

        // Before Windows Installer stops the service itself, or the state saved for the upgrade would always be "Stopped".
        string anchor = schedule is PowerForgeInstallerMajorUpgradeSchedule.AfterInstallExecute or
            PowerForgeInstallerMajorUpgradeSchedule.AfterInstallExecuteAgain or
            PowerForgeInstallerMajorUpgradeSchedule.AfterInstallFinalize
                ? windowsInstallerStopsService ? "StopServices" : "InstallFiles"
                : "RemoveExistingProducts";

        for (int index = 0; index < actions.Count; index++)
        {
            var action = actions[index];
            string before = index + 1 < actions.Count
                ? actions[index + 1].ActionId
                : anchor;
            sequence.Add(new XElement(
                WixNamespace + "Custom",
                new XAttribute("Action", action.ActionId),
                new XAttribute("Before", before),
                new XAttribute("Condition", action.Condition)));
        }
    }

    private sealed class UpgradePreparationAction
    {
        public UpgradePreparationAction(string actionId, string condition)
        {
            ActionId = actionId;
            Condition = condition;
        }

        public string ActionId { get; }

        public string Condition { get; }
    }

    private static XElement CreateQuietExecAction(string id, string execute, bool hideTarget = false)
    {
        var element = new XElement(
            WixNamespace + "CustomAction",
            new XAttribute("Id", id),
            new XAttribute("BinaryRef", "Wix4UtilCA_$(sys.BUILDARCHSHORT)"),
            new XAttribute("DllEntry", "WixQuietExec"),
            new XAttribute("Execute", execute),
            new XAttribute("Return", "check"));
        if (!string.Equals(execute, "immediate", StringComparison.OrdinalIgnoreCase))
            element.Add(new XAttribute("Impersonate", "no"));
        if (hideTarget)
            element.Add(new XAttribute("HideTarget", "yes"));
        return element;
    }

    private static XElement CreateExistingServiceSearch(string propertyId, PowerForgeInstallerServiceComponent service)
        => new(
            WixNamespace + "Property",
            new XAttribute("Id", propertyId),
            new XAttribute("Secure", "yes"),
            new XElement(
                WixNamespace + "RegistrySearch",
                new XAttribute("Id", propertyId + "_SEARCH"),
                new XAttribute("Root", "HKLM"),
                new XAttribute("Key", "SYSTEM\\CurrentControlSet\\Services\\" + service.ServiceName),
                new XAttribute("Name", "ImagePath"),
                new XAttribute("Type", "raw")));

    private static XElement CreateSetInstallCommand(string id, string actionId, string command)
        => new(
            WixNamespace + "CustomAction",
            new XAttribute("Id", id),
            new XAttribute("Property", actionId),
            new XAttribute("Value", command),
            new XAttribute("Execute", "immediate"));

    private static string BuildBackupCommand(
        PowerForgeInstallerServiceComponent service,
        string backupPath)
    {
        string serviceName = EscapePowerShellSingleQuoted(service.ServiceName);
        string backup = EscapePowerShellSingleQuoted(backupPath);
        string command = "$b='" + backup +
                         "';rm $b -ea 0;$p=(gwmi win32_service|? Name -eq '" + serviceName +
                         "').PathName;if(!$p){throw 'ImagePath'};$p|Out-File $b -NoN -NoC -ea Stop";
        return BuildPowerShellCommand(service, "backup", command);
    }

    private static string BuildRollbackCommand(
        PowerForgeInstallerServiceComponent service,
        string backupPath)
    {
        string serviceName = EscapePowerShellSingleQuoted(service.ServiceName);
        string backup = EscapePowerShellSingleQuoted(backupPath);
        // ImagePath alone cannot recreate a missing service's identity or startup policy safely.
        // Windows PowerShell's native argument binder also requires escaping embedded ImagePath quotes.
        const string nativeImagePath = """($p -replace '(\\*)"', '$1$1\"' -replace '(\\+)$','$1$1')""";
        string command = "$b='" + backup +
                         "';$p=gc -Raw $b;&sc.exe config '" + serviceName + "' binPath= " + nativeImagePath + " >$null;" +
                         "if(!$?){exit 1};rm $b -ea 0";
        return BuildPowerShellCommand(service, "rollback", command);
    }

    private static string BuildCleanupCommand(
        PowerForgeInstallerServiceComponent service,
        string backupPath)
    {
        string backup = EscapePowerShellSingleQuoted(backupPath);
        return BuildPowerShellCommand(service, "cleanup", "$b='" + backup + "';rm $b -ea 0;if(Test-Path ($b+'.s')){rm ($b+'.s') -ea 0}");
    }

    private static string BuildPowerShellCommand(
        PowerForgeInstallerServiceComponent service,
        string purpose,
        string command)
    {
        string result = "\"powershell.exe\" -nop -c " + ProcessRunner.QuoteArgument(command);
        if (result.Length > 255)
        {
            throw new InvalidOperationException(
                $"Service '{service.ServiceName}' {purpose} command is {result.Length} characters; " +
                "WiX CustomAction.Target supports at most 255. Shorten ServiceName or ScriptInstall.BackupPath.");
        }

        return result;
    }

    private static string BuildStopCommand(
        PowerForgeInstallerServiceComponent service,
        PowerForgeInstallerServiceScriptInstall script)
    {
        var command = "\"[%ComSpec]\" /c sc.exe stop \"" + service.ServiceName + "\" >nul 2>nul";
        if (script.StopDelaySeconds > 0)
        {
            var pingCount = script.StopDelaySeconds + 1;
            command += " & ping 127.0.0.1 -n " + pingCount.ToString(CultureInfo.InvariantCulture) + " >nul";
        }

        return command + " & exit /b 0";
    }

    private static ServiceScriptActionIds BuildIds(string serviceComponentId)
    {
        var prefix = serviceComponentId.Length <= 32
            ? serviceComponentId
            : serviceComponentId.Substring(0, 32) + "_" + HashId(serviceComponentId);
        return new ServiceScriptActionIds(
            BuildActionId(prefix, "BackupImagePath"),
            BuildActionId(prefix, "SetBackupCommand"),
            BuildActionId(prefix, "RollbackImagePath"),
            BuildActionId(prefix, "SetRollbackCommand"),
            BuildActionId(prefix, "CleanupImagePath"),
            BuildActionId(prefix, "SetCleanupCommand"),
            BuildActionId(prefix, "SetStopService"),
            BuildActionId(prefix, "StopService"),
            BuildActionId(prefix, "InstallService"),
            BuildActionId(prefix, "SetInstallService"),
            BuildActionId(prefix, "SetInstallServiceUpgrade"),
            BuildActionId(prefix, "UninstallService"),
            BuildActionId(prefix, "SetUninstallService"),
            "PF_" + HashId(serviceComponentId).ToUpperInvariant() + "_SERVICE_EXISTS");
    }

    private static string BuildActionId(string prefix, string suffix)
        => prefix + "." + suffix;

    private static string ResolveBackupPath(
        PowerForgeInstallerServiceComponent service,
        PowerForgeInstallerServiceScriptInstall script)
        => ReplaceToken(
            ReplaceToken(script.BackupPath, "{serviceId}", service.Id),
            "{serviceName}",
            service.ServiceName);

    private static string ReplaceToken(string value, string token, string replacement)
        => Regex.Replace(
            value,
            Regex.Escape(token),
            _ => replacement,
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static string EscapePowerShellSingleQuoted(string value)
        => (value ?? string.Empty).Replace("'", "''");

    private static string CombineConditions(params string[] conditions)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var parts = conditions
            .Where(condition => !string.IsNullOrWhiteSpace(condition))
            .Select(condition => condition.Trim())
            .Where(condition => seen.Add(condition))
            .Select(condition => "(" + condition + ")")
            .ToArray();
        return string.Join(" AND ", parts);
    }

    private static bool CanUseExistingServiceUpgradeSignal(PowerForgeInstallerServiceComponent service)
        => service.ScriptInstall?.SuppressServiceControl == true ||
           !RemovesServiceDuringInstall(service.ControlRemove);

    private static bool RemovesServiceDuringInstall(string? controlRemove)
        => string.Equals(controlRemove, "install", StringComparison.OrdinalIgnoreCase) ||
           string.Equals(controlRemove, "both", StringComparison.OrdinalIgnoreCase);

    internal static string HashId(string value)
    {
        using var sha256 = SHA256.Create();
        var bytes = sha256.ComputeHash(Encoding.UTF8.GetBytes(value));
        return BitConverter.ToString(bytes, 0, 5).Replace("-", string.Empty);
    }

    private sealed class ServiceScriptActionIds
    {
        internal ServiceScriptActionIds(
            string backupImagePathId,
            string setBackupCommandId,
            string rollbackImagePathId,
            string setRollbackCommandId,
            string cleanupImagePathId,
            string setCleanupCommandId,
            string setStopServiceId,
            string stopServiceId,
            string installServiceId,
            string setInstallStandardId,
            string setInstallUpgradeId,
            string uninstallServiceId,
            string setUninstallServiceId,
            string serviceExistsPropertyId)
        {
            BackupImagePathId = backupImagePathId;
            SetBackupCommandId = setBackupCommandId;
            RollbackImagePathId = rollbackImagePathId;
            SetRollbackCommandId = setRollbackCommandId;
            CleanupImagePathId = cleanupImagePathId;
            SetCleanupCommandId = setCleanupCommandId;
            SetStopServiceId = setStopServiceId;
            StopServiceId = stopServiceId;
            InstallServiceId = installServiceId;
            SetInstallStandardId = setInstallStandardId;
            SetInstallUpgradeId = setInstallUpgradeId;
            UninstallServiceId = uninstallServiceId;
            SetUninstallServiceId = setUninstallServiceId;
            ServiceExistsPropertyId = serviceExistsPropertyId;
        }

        internal string BackupImagePathId { get; }
        internal string SetBackupCommandId { get; }
        internal string RollbackImagePathId { get; }
        internal string SetRollbackCommandId { get; }
        internal string CleanupImagePathId { get; }
        internal string SetCleanupCommandId { get; }
        internal string SetStopServiceId { get; }
        internal string StopServiceId { get; }
        internal string InstallServiceId { get; }
        internal string SetInstallStandardId { get; }
        internal string SetInstallUpgradeId { get; }
        internal string UninstallServiceId { get; }
        internal string SetUninstallServiceId { get; }
        internal string ServiceExistsPropertyId { get; }
    }
}
