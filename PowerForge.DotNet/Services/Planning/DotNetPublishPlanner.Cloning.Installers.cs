namespace PowerForge;

internal static partial class DotNetPublishPlanner
{
    private static DotNetPublishOutputs CloneOutputs(DotNetPublishOutputs outputs)
    {
        outputs ??= new DotNetPublishOutputs();
        return new DotNetPublishOutputs
        {
            ManifestJsonPath = outputs.ManifestJsonPath,
            ManifestTextPath = outputs.ManifestTextPath,
            ChecksumsPath = outputs.ChecksumsPath,
            RunReportPath = outputs.RunReportPath,
            RunReportMarkdownPath = outputs.RunReportMarkdownPath
        };
    }

    private static DotNetPublishProject[] CloneProjects(DotNetPublishProject[] projects)
    {
        return (projects ?? Array.Empty<DotNetPublishProject>())
            .Where(p => p is not null)
            .Select(p => new DotNetPublishProject
            {
                Id = p.Id,
                Path = p.Path,
                Group = p.Group
            })
            .ToArray();
    }

    private static DotNetPublishInstaller[] CloneInstallers(DotNetPublishInstaller[] installers)
    {
        return (installers ?? Array.Empty<DotNetPublishInstaller>())
            .Where(i => i is not null)
            .Select(i => new DotNetPublishInstaller
            {
                Id = i.Id,
                Kind = i.Kind,
                PrepareFromTarget = i.PrepareFromTarget,
                PrepareFromBundleId = i.PrepareFromBundleId,
                Runtimes = NormalizeStrings(i.Runtimes),
                Frameworks = NormalizeStrings(i.Frameworks),
                Styles = NormalizeStyles(i.Styles),
                StagingPath = i.StagingPath,
                ManifestPath = i.ManifestPath,
                OutputPath = i.OutputPath,
                OutputName = i.OutputName,
                InstallerProjectId = i.InstallerProjectId,
                InstallerProjectPath = i.InstallerProjectPath,
                Authoring = CloneInstallerDefinition(i.Authoring),
                Harvest = i.Harvest,
                HarvestPath = i.HarvestPath,
                HarvestDirectoryRefId = i.HarvestDirectoryRefId,
                HarvestComponentGroupId = i.HarvestComponentGroupId,
                HarvestExcludePatterns = NormalizeStrings(i.HarvestExcludePatterns),
                Versioning = CloneMsiVersionOptions(i.Versioning),
                MsBuildProperties = CloneDictionary(i.MsBuildProperties),
                SignProfile = i.SignProfile,
                Sign = DotNetPublishSigningProfileResolver.CloneSignOptions(i.Sign),
                SignOverrides = DotNetPublishSigningProfileResolver.CloneSignPatch(i.SignOverrides),
                ClientLicense = CloneMsiClientLicenseOptions(i.ClientLicense),
                Debian = CloneDebianOptions(i.Debian),
                MacApp = CloneMacAppOptions(i.MacApp)
            })
            .ToArray();
    }

    private static DotNetPublishDebianOptions? CloneDebianOptions(DotNetPublishDebianOptions? options)
    {
        if (options is null)
            return null;

        return new DotNetPublishDebianOptions
        {
            PackageName = options.PackageName,
            Version = options.Version,
            Maintainer = options.Maintainer,
            Description = options.Description,
            Executable = options.Executable,
            CommandName = options.CommandName,
            InstallDirectoryName = options.InstallDirectoryName,
            Depends = options.Depends,
            Section = options.Section,
            Priority = options.Priority,
            Architecture = options.Architecture,
            DesktopName = options.DesktopName,
            DesktopComment = options.DesktopComment,
            DesktopCategories = options.DesktopCategories,
            MimeTypes = options.MimeTypes,
            StartupWmClass = options.StartupWmClass,
            IconPath = options.IconPath,
            IconSize = options.IconSize
        };
    }

    private static DotNetPublishMacAppOptions? CloneMacAppOptions(DotNetPublishMacAppOptions? options)
    {
        if (options is null)
            return null;

        return new DotNetPublishMacAppOptions
        {
            BundleIdentifier = options.BundleIdentifier,
            BundleName = options.BundleName,
            Version = options.Version,
            BuildNumber = options.BuildNumber,
            Executable = options.Executable,
            IconPath = options.IconPath,
            MinimumSystemVersion = options.MinimumSystemVersion,
            Category = options.Category,
            Copyright = options.Copyright,
            DocumentExtensions = NormalizeStrings(options.DocumentExtensions),
            CodesignIdentity = options.CodesignIdentity,
            AppStore = options.AppStore,
            DevelopmentOnly = options.DevelopmentOnly,
            TeamId = options.TeamId,
            InstallerSigningIdentity = options.InstallerSigningIdentity,
            ProvisioningProfilePath = options.ProvisioningProfilePath,
            ThirdPartyNoticesManifestPath = options.ThirdPartyNoticesManifestPath,
            DependenciesPath = options.DependenciesPath,
            HardenedRuntime = options.HardenedRuntime,
            Timestamp = options.Timestamp,
            EntitlementsPath = options.EntitlementsPath
        };
    }

    internal static PowerForgeInstallerDefinition? CloneInstallerDefinition(PowerForgeInstallerDefinition? definition)
    {
        if (definition is null)
            return null;

        var clone = new PowerForgeInstallerDefinition
        {
            Product = new PowerForgeInstallerProduct
            {
                Name = definition.Product.Name,
                Manufacturer = definition.Product.Manufacturer,
                Version = definition.Product.Version,
                UpgradeCode = definition.Product.UpgradeCode,
                Scope = definition.Product.Scope,
                MajorUpgradeSchedule = definition.Product.MajorUpgradeSchedule,
                DowngradeErrorMessage = definition.Product.DowngradeErrorMessage,
                IconPath = definition.Product.IconPath
            },
            InstallDirectoryId = definition.InstallDirectoryId,
            CompanyFolderName = definition.CompanyFolderName,
            UseCompanyFolder = definition.UseCompanyFolder,
            InstallDirectoryName = definition.InstallDirectoryName,
            UpgradeSummary = definition.UpgradeSummary,
            RememberInstallFolder = definition.RememberInstallFolder,
            SettingsRegistryKey = definition.SettingsRegistryKey,
            PayloadComponentGroupId = definition.PayloadComponentGroupId,
            ExitLaunch = definition.ExitLaunch is null
                ? null
                : new PowerForgeInstallerExitLaunch
                {
                    Enabled = definition.ExitLaunch.Enabled,
                    Text = definition.ExitLaunch.Text,
                    Target = definition.ExitLaunch.Target,
                    EscapeLiteralBrackets = definition.ExitLaunch.EscapeLiteralBrackets,
                    Condition = definition.ExitLaunch.Condition
                },
            LicenseAgreement = definition.LicenseAgreement is null
                ? null
                : new PowerForgeInstallerLicenseAgreement
                {
                    Enabled = definition.LicenseAgreement.Enabled,
                    Path = definition.LicenseAgreement.Path,
                    VariableId = definition.LicenseAgreement.VariableId
                }
        };

        foreach (var input in definition.Inputs)
        {
            if (input is null) continue;
            var inputClone = new PowerForgeInstallerInput
            {
                Id = input.Id,
                PropertyName = input.PropertyName,
                Label = input.Label,
                Description = input.Description,
                Kind = input.Kind,
                DefaultValue = input.DefaultValue,
                Secure = input.Secure,
                Hidden = input.Hidden,
                Required = input.Required,
                RequiredMessage = input.RequiredMessage,
                MinLength = input.MinLength,
                MaxLength = input.MaxLength,
                ValidationPattern = input.ValidationPattern,
                ValidationMessage = input.ValidationMessage,
                Remember = input.Remember,
                RegistrySearch = input.RegistrySearch is null
                    ? null
                    : new PowerForgeInstallerRegistrySearch
                    {
                        Id = input.RegistrySearch.Id,
                        Root = input.RegistrySearch.Root,
                        Key = input.RegistrySearch.Key,
                        Name = input.RegistrySearch.Name,
                        Type = input.RegistrySearch.Type
                    }
            };
            foreach (var choice in input.Choices)
            {
                if (choice is null) continue;
                inputClone.Choices.Add(new PowerForgeInstallerInputChoice
                {
                    Value = choice.Value,
                    Text = choice.Text
                });
            }
            clone.Inputs.Add(inputClone);
        }

        foreach (var condition in definition.LaunchConditions)
        {
            if (condition is null) continue;
            clone.LaunchConditions.Add(new PowerForgeInstallerLaunchCondition
            {
                Condition = condition.Condition,
                Message = condition.Message
            });
        }

        foreach (var dialog in definition.Dialogs)
        {
            if (dialog is null) continue;
            var dialogClone = new PowerForgeInstallerDialog
            {
                Id = dialog.Id,
                Title = dialog.Title,
                Description = dialog.Description
            };
            dialogClone.InputIds.AddRange(dialog.InputIds);
            foreach (var action in dialog.Actions)
            {
                if (action is null) continue;
                dialogClone.Actions.Add(new PowerForgeInstallerDialogAction
                {
                    Id = action.Id,
                    Text = action.Text,
                    Target = action.Target,
                    EscapeLiteralBrackets = action.EscapeLiteralBrackets,
                    Condition = action.Condition
                });
            }
            clone.Dialogs.Add(dialogClone);
        }

        foreach (var tree in definition.Directories)
        {
            if (tree is null) continue;
            var treeClone = new PowerForgeInstallerDirectoryTree
            {
                StandardDirectoryId = tree.StandardDirectoryId,
                DirectoryRefId = tree.DirectoryRefId
            };
            foreach (var segment in tree.Segments)
            {
                if (segment is null) continue;
                treeClone.Segments.Add(new PowerForgeInstallerDirectorySegment
                {
                    Id = segment.Id,
                    Name = segment.Name
                });
            }
            clone.Directories.Add(treeClone);
        }

        foreach (var component in definition.Components)
        {
            var componentClone = CloneInstallerComponent(component);
            if (componentClone is not null)
                clone.Components.Add(componentClone);
        }

        foreach (var action in definition.ExecutableActions)
        {
            if (action is null) continue;
            clone.ExecutableActions.Add(new PowerForgeInstallerExecutableAction
            {
                Id = action.Id,
                FileRef = action.FileRef,
                Arguments = action.Arguments,
                Execution = action.Execution,
                Condition = action.Condition,
                Before = action.Before,
                After = action.After,
                ImpersonateNo = action.ImpersonateNo,
                HideTarget = action.HideTarget,
                Return = action.Return,
                Host = action.Host
            });
        }

        return clone;
    }

    private static PowerForgeInstallerComponent? CloneInstallerComponent(PowerForgeInstallerComponent? component)
    {
        if (component is null)
            return null;

        PowerForgeInstallerComponent clone = component switch
        {
            PowerForgeInstallerFileComponent file => new PowerForgeInstallerFileComponent
            {
                FileId = file.FileId,
                Source = file.Source,
                Name = file.Name,
                KeyPath = file.KeyPath,
                Permanent = file.Permanent,
                NeverOverwrite = file.NeverOverwrite
            },
            PowerForgeInstallerFolderComponent folder => new PowerForgeInstallerFolderComponent
            {
                Permanent = folder.Permanent,
                Permissions = folder.Permissions
                    .Where(permission => permission is not null)
                    .Select(permission => new PowerForgeInstallerFolderPermission
                    {
                        ServiceId = permission.ServiceId,
                        Access = permission.Access
                    })
                    .ToList()
            },
            PowerForgeInstallerRemoveFolderComponent removeFolder => new PowerForgeInstallerRemoveFolderComponent
            {
                Condition = removeFolder.Condition,
                PropertyName = removeFolder.PropertyName
            },
            PowerForgeInstallerServiceComponent service => new PowerForgeInstallerServiceComponent
            {
                FileId = service.FileId,
                Source = service.Source,
                ServiceName = service.ServiceName,
                DisplayName = service.DisplayName,
                Description = service.Description,
                Arguments = service.Arguments,
                Account = service.Account,
                AccountPropertyName = service.AccountPropertyName,
                PasswordPropertyName = service.PasswordPropertyName,
                Start = service.Start,
                DelayedAutoStart = service.DelayedAutoStart,
                ControlStart = service.ControlStart,
                ControlStop = service.ControlStop,
                ControlRemove = service.ControlRemove,
                ScriptInstall = CloneServiceScriptInstall(service.ScriptInstall),
                Recovery = CloneServiceRecovery(service.Recovery),
                Dependencies = service.Dependencies
                    .Where(dependency => dependency is not null)
                    .Select(dependency => new PowerForgeInstallerServiceDependency
                    {
                        Name = dependency.Name,
                        Group = dependency.Group
                    })
                    .ToList(),
                StartPropertyName = service.StartPropertyName,
                PreserveExistingAccount = service.PreserveExistingAccount,
                PreserveExistingStartType = service.PreserveExistingStartType,
                FirewallExceptions = service.FirewallExceptions
                    .Where(rule => rule is not null)
                    .Select(CloneFirewallException)
                    .ToList()
            },
            PowerForgeInstallerRegistryValueComponent registryValue => new PowerForgeInstallerRegistryValueComponent
            {
                Root = registryValue.Root,
                Key = registryValue.Key,
                Name = registryValue.Name,
                Value = registryValue.Value,
                ValueProperty = registryValue.ValueProperty,
                ValueType = registryValue.ValueType,
                KeyPath = registryValue.KeyPath,
                Condition = registryValue.Condition
            },
            PowerForgeInstallerShortcutComponent shortcut => new PowerForgeInstallerShortcutComponent
            {
                ShortcutId = shortcut.ShortcutId,
                Name = shortcut.Name,
                TargetFileId = shortcut.TargetFileId,
                Target = shortcut.Target,
                Arguments = shortcut.Arguments,
                WorkingDirectoryId = shortcut.WorkingDirectoryId,
                RegistryKey = shortcut.RegistryKey,
                RegistryValueName = shortcut.RegistryValueName,
                Condition = shortcut.Condition
            },
            PowerForgeInstallerUrlShortcutComponent urlShortcut => new PowerForgeInstallerUrlShortcutComponent
            {
                ShortcutId = urlShortcut.ShortcutId,
                Name = urlShortcut.Name,
                Url = urlShortcut.Url,
                EscapeLiteralBrackets = urlShortcut.EscapeLiteralBrackets,
                IconFile = urlShortcut.IconFile,
                RegistryKey = urlShortcut.RegistryKey,
                RegistryValueName = urlShortcut.RegistryValueName
            },
            PowerForgeInstallerEnvironmentVariableComponent environmentVariable => new PowerForgeInstallerEnvironmentVariableComponent
            {
                Name = environmentVariable.Name,
                Value = environmentVariable.Value,
                ValueProperty = environmentVariable.ValueProperty,
                PreserveExistingValue = environmentVariable.PreserveExistingValue,
                RegistryKey = environmentVariable.RegistryKey
            },
            _ => throw new NotSupportedException($"Unsupported installer component type '{component.GetType().FullName}'.")
        };

        clone.Id = component.Id;
        clone.DirectoryRefId = component.DirectoryRefId;
        clone.Guid = component.Guid;
        return clone;
    }

    private static PowerForgeInstallerServiceRecovery? CloneServiceRecovery(PowerForgeInstallerServiceRecovery? recovery)
    {
        if (recovery is null)
            return null;

        return new PowerForgeInstallerServiceRecovery
        {
            ResetPeriodSeconds = recovery.ResetPeriodSeconds,
            RestartDelaySeconds = recovery.RestartDelaySeconds,
            RestartDelaySequenceSeconds = (recovery.RestartDelaySequenceSeconds ?? Array.Empty<int>()).ToArray(),
            ApplyToNonCrashFailures = recovery.ApplyToNonCrashFailures
        };
    }

    private static PowerForgeInstallerFirewallException CloneFirewallException(PowerForgeInstallerFirewallException rule)
        => new()
        {
            Id = rule.Id,
            Name = rule.Name,
            Description = rule.Description,
            Port = rule.Port,
            Protocol = rule.Protocol,
            Profile = rule.Profile,
            Scope = rule.Scope,
            RemoteAddresses = rule.RemoteAddresses.ToList(),
            IgnoreFailure = rule.IgnoreFailure
        };

    private static PowerForgeInstallerServiceScriptInstall? CloneServiceScriptInstall(PowerForgeInstallerServiceScriptInstall? script)
    {
        if (script is null)
            return null;

        return new PowerForgeInstallerServiceScriptInstall
        {
            Command = script.Command,
            UpgradeCommand = script.UpgradeCommand,
            UninstallCommand = script.UninstallCommand,
            UninstallCondition = script.UninstallCondition,
            SuppressServiceControl = script.SuppressServiceControl,
            Condition = script.Condition,
            BackupExistingImagePath = script.BackupExistingImagePath,
            BackupPath = script.BackupPath,
            StopServiceForUpgrade = script.StopServiceForUpgrade,
            StopDelaySeconds = script.StopDelaySeconds
        };
    }
}
