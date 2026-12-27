#requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $EvidencePath,
    [ValidateSet('win-x64', 'linux-x64')] [string] $RuntimeIdentifier,
    [ValidateRange(1, 32)] [int] $MaxParallelThreads = 4,
    [ValidateSet('Fast', 'Full')] [string] $Lane = 'Fast',
    [ValidateSet('Enforce', 'RecordOnly')] [string] $PerformancePolicy = 'Enforce',
    [string] $ArtifactsPath,
    [ValidateSet('All', 'Contracts', 'Corpus')] [string] $Phase = 'All',
    [switch] $NoBuild
)

$ErrorActionPreference = 'Stop'
$osArchitecture = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture
$processArchitecture = [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture
$hostRuntimeIdentifier = if ($IsWindows) { 'win-x64' } elseif ($IsLinux) { 'linux-x64' } else { $null }
if (-not $hostRuntimeIdentifier -or
    $osArchitecture -ne [Runtime.InteropServices.Architecture]::X64 -or
    $processArchitecture -ne [Runtime.InteropServices.Architecture]::X64) {
    throw "Compiler qualification supports only Windows x64 and Linux x64 hosts running an x64 PowerShell process. Current OS: $([Runtime.InteropServices.RuntimeInformation]::OSDescription); OS architecture: $osArchitecture; process architecture: $processArchitecture."
}
if (-not $PSBoundParameters.ContainsKey('RuntimeIdentifier')) {
    $RuntimeIdentifier = $hostRuntimeIdentifier
}
if ($RuntimeIdentifier -ne $hostRuntimeIdentifier) {
    throw "Compiler qualification runtime '$RuntimeIdentifier' does not match the current host '$hostRuntimeIdentifier' (PowerShell process architecture: $processArchitecture). Use the matching runtime or omit -RuntimeIdentifier."
}
$requirePinnedOracle = $env:POWERFORGE_REQUIRE_PINNED_SEMANTIC_HOSTS -eq 'true'
if ($requirePinnedOracle -and (-not $IsWindows -or
    [string]::IsNullOrWhiteSpace($env:POWERFORGE_PWSH76_PATH) -or
    -not (Test-Path -LiteralPath $env:POWERFORGE_PWSH76_PATH -PathType Leaf))) {
    throw 'The pinned semantic oracle requires Windows x64 and POWERFORGE_PWSH76_PATH to identify the pinned PowerShell 7.6 executable.'
}
$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$previousCliPath = $env:POWERFORGE_TEST_CLI_ASSEMBLY_PATH
$cliAssemblyPath = if ($PSBoundParameters.ContainsKey('ArtifactsPath')) {
    if ([string]::IsNullOrWhiteSpace($ArtifactsPath)) { throw '-ArtifactsPath must identify the SDK artifacts root.' }
    $ArtifactsPath = [IO.Path]::GetFullPath($ArtifactsPath)
    Join-Path $ArtifactsPath 'bin/PowerForge.Cli/release_net10.0/PowerForge.Cli.dll'
} elseif ($previousCliPath) { $previousCliPath }
else { Join-Path $repositoryRoot 'PowerForge.Cli/bin/Release/net10.0/PowerForge.Cli.dll' }
if (($NoBuild -and $ArtifactsPath) -or (-not $ArtifactsPath -and $previousCliPath)) {
    if (-not [IO.Path]::IsPathFullyQualified($cliAssemblyPath) -or
        [IO.Path]::GetFileName($cliAssemblyPath) -cne 'PowerForge.Cli.dll' -or
        -not (Test-Path -LiteralPath $cliAssemblyPath -PathType Leaf)) {
        throw "The selected prebuilt test CLI must be an absolute existing PowerForge.Cli.dll path: $cliAssemblyPath"
    }
}
$EvidencePath = [IO.Path]::GetFullPath($EvidencePath)
New-Item -ItemType Directory -Path $EvidencePath -Force | Out-Null
$requiredFamilies = @{
    'project removed-target recovery' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.Project_OfflineRestoreAuthenticatesRemovedTargetsBeforeRequalifyingCurrentSelection*'
    'compiled script parity' = 'PowerForge.Tests.PowerShellDynamicCompilationTests.CompiledScriptWritesWhatPowerShellWrites*'
    'empty executable entry' = 'PowerForge.Tests.PowerShellCompilationArtifactHardeningTests.Build_EmptyExecutableEntryPointExitsWithoutOutput*'
    'corpus performance disposition' = 'PowerForge.Tests.PowerShellCompilationArtifactHardeningTests.PublicCorpusPerformancePolicyRecordsOnlyKnownTimingBudgets*'
    'Linux runtime storage' = 'PowerForge.Tests.PowerShellCompilationArtifactHardeningTests.CorpusTimingRejectsWindowsMountedOrUnknownLinuxRuntime*'
    'module timing identity' = 'PowerForge.Tests.PowerShellCompilationArtifactHardeningTests.ModuleTimingRejectsChangedSourceOrExecutablePayloadWithUnchangedManifest*'
    'runtime trace storage' = 'PowerForge.Tests.PowerShellCompilationArtifactHardeningTests.RuntimeTraceResolutionChecksTheResolvedLibrariesBeforeAcceptingSamples*'
    'retained timing payload' = 'PowerForge.Tests.PowerShellCompilationArtifactHardeningTests.ModuleTimingSelectsTheRecordedPayloadWhenRetainedManifestsMatch*'
    'timing output safety' = 'PowerForge.Tests.PowerShellCompilationArtifactHardeningTests.TimingEvidenceCreationUsesPowerShellLocationAndPreservesExistingInput*'
    'compiler snapshot isolation' = 'PowerForge.Tests.PowerShellCompilationArtifactHardeningTests.CorpusCompilerSnapshotExecutesOriginalFilesAfterTheBuildDirectoryChanges*'
    'source launcher identity' = 'PowerForge.Tests.PowerShellCompilationArtifactHardeningTests.SourceTimingRetainsLauncherAndChecksUnderlyingHostFiles*'
    'profile module identity' = 'PowerForge.Tests.PowerShellCompilationArtifactHardeningTests.ModuleProfileRejectsAManifestForAnotherPacketModuleBeforeInvocation*'
    'cached hosted invocation state' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.NativeCaptureAssignments_PreserveConstraintsStorageAndEvaluationOrder*'
    'final emitted unit ownership' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.FailureMap*'
    'bound semantics' = 'PowerForge.Tests.PowerShellCompilationBoundPipelineTests.*'
    'census disposition' = 'PowerForge.Tests.PowerShellCompilationCensusTests.*'
    'supported arithmetic fuzz' = 'PowerForge.Tests.PowerShellCompilationFuzzTests.*'
    'stable vector output' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.CompleteWorkflow_PinnedStableVectorCapturesPreservePowerShellOutput*'
    'ABI compatibility' = 'PowerForge.Tests.PowerShellCompilationAbiCompatibilityTests.*'
    'package publication' = 'PowerForge.Tests.PowerShellCompilationPackagePublicationTests.*'
    'library packaging' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.LibraryPackage_*'
    'provider consumption' = 'PowerForge.Tests.PowerShellCompilationProviderPackageTests.ArtifactBuildRequiresReviewedProviderLockAndExecutesAdapter*'
    'provider lifecycle' = 'PowerForge.Tests.PowerShellCompilationProviderPackageTests.ExecutableProviderMatrixRoutesValuesCardinalityStreamsAndErrors*'
    'provider dependency closure' = 'PowerForge.Tests.PowerShellCompilationProviderPackageTests.ExecutableProviderCarriesAndInvokesItsLockedManagedDependencyClosure*'
    'project NuGet CLI' = 'PowerForge.Tests.PowerForgeCliPowerShellCompilationTests.ProjectPackCli_*'
    'executable source containment' = 'PowerForge.Tests.PowerShellCompilationInputResolverTests.Resolve_RejectsExecutableSourcesOutsideTheEntrypointDirectory*'
    'reviewed loose executable' = 'PowerForge.Tests.PowerForgeCliPowerShellCompilationTests.BuildStrictMultiFileExecutable_UsesExplicitEntrypointAndDirectLocalCalls*'
    'reviewed loose source root' = 'PowerForge.Tests.PowerForgeCliPowerShellCompilationTests.ReviewedBuild_PreservesTheCommonRootForLooseSources*'
    'loose source failure mapping' = 'PowerForge.Tests.PowerForgeCliPowerShellCompilationTests.Build_MapsOmittedLooseSourceToThePublishedDocument*'
    'cmdlet complete-module selection' = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.ArtifactCmdletPreparesCompleteModuleWithDynamicRuntimeSources*'
    'project grouped diagnostics' = 'PowerForge.Tests.PowerShellCompilationProjectDiagnosticsTests.*'
    'project diagnostics CLI' = 'PowerForge.Tests.PowerForgeCliPowerShellCompilationTests.ProjectDiagnosticsCli_ShowsGroupedShapingCallsAndCorrectFailureStatus*'
    'project module lifecycle' = 'PowerForge.Tests.PowerShellCompilationProjectWorkflowTests.ProjectWorkflow_UsesReviewedLocksOfflineEnvironmentAndQualifiedPackage*'
    'project module acceptance' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.Project_ModuleAcceptanceScriptQualifiesBuiltAndInstalledArtifactsAndRejectsChangedBytes*'
    'module acceptance source encoding' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.ModuleAcceptanceSourceEncodingMatchesNativeFileOnBothHosts*'
    'module acceptance snapshot' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.ModuleAcceptanceExecutesVerifiedSnapshotWithNativePathsAndIsolatedAutoload*'
    'module acceptance timeout' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.ModuleAcceptanceEnforcesTheTimeoutDeclaredInTheProject*'
    'project executable installation' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.Project_ExecutablePackagePreservesQualifiedPermissionsAndRunsAfterInstall*'
    'hosted lifecycle metadata admission' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.Plan_HostedLifecyclePromotesOnlyRepresentableValidationMetadata*'
    'hosted lifecycle validation compatibility' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.Build_HybridLifecyclePreservesUnrepresentedValidationMetadata*'
    'conditional declaration execution' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.ConditionalDeclarations_ArtifactPreservesSelectedBodyReplacementAndNativeMetadata*'
    'retained executable console presentation' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.Build_PackageConsolePreservesFormattingStreamsAndAuthoredErrors*'
    'module rebuild composition' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.ModuleRebuild_*'
    'basic-function Test-Path command lookup' = 'PowerForge.Tests.PowerShellCompilationArtifactHardeningTests.Build_HybridBasicFunctionKeepsTestPathOnPowerShellCommandLookup*'
}
$windowsRequiredFamilies = @{
    'reproducible Windows NativeAOT executable' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.Build_WindowsNativeAotExecutableIsByteIdenticalAcrossFreshWorkspaces*'
    'native delegate conversion' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.NativeDelegateCasts_PreserveArgumentsDynamicScopeOutputAndEscape*'
    'native launcher argument order' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.Build_HybridNativeScriptRootPreservesOrderedUnboundArguments*'
    'native Hybrid executable console presentation' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.Build_NativeHybridConsolePreservesFormattingStreamsAndAuthoredErrors*'
    'project Windows launch path' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.Project_ExecutableInstallRejectsUnlaunchablePathBeforeCreatingInstallation*'
    'project run' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.Project_RunRebuildsEditedSource*'
    'project launch integrity' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.Project_RunRejectsArtifactReplacementAtLaunchBoundary*'
    'project watch lifecycle' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.Project_WatchStopsRunningApplication*'
    'project CLI streams' = 'PowerForge.Tests.PowerForgeCliPowerShellCompilationTests.ProjectRunCli_*'
    'project NuGet consumption' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.Project_NuGetPackRebuildsLockedLibraryAndRunsOrdinaryConsumer*'
    'project runtime-pack diagnostics CLI' = 'PowerForge.Tests.PowerForgeCliPowerShellCompilationTests.ProjectDiagnosticsCli_UsesAcquiredRuntimePackWithEmptyGlobalCache*'
    'native owned declarations' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.Build_HybridNativeScriptRootPreservesOwnedFunctionDeclarations*'
    'project offline recovery integrity' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.Project_OfflineRestoreRejectsTamperedHistoricalEnvironmentAfterInvocationEdit*'
    'project declared test invocation' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.Project_TestAndInstallUseDeclaredArgumentsAndWorkingDirectoryWithRevisionBoundEvidence*'
    'project clean legacy import errors' = 'PowerForge.Tests.PowerShellCompilationProjectModuleImportTests.Project_CleanLegacyModuleImportCannotAcceptDeepPayloadErrors*'
    'project legacy payload path' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.Project_LegacyModuleInstallRejectsDeepPayloadBeforeCreatingInstallation*'
    'native source load timing' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.Project_NativeScriptClosureLoadsAtAuthoredPointWithArgumentsAndWorkingDirectory*'
    'native source operand integrity' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.Build_NativeScriptClosureRejectsLiveJoinPathReplacementToExternalOrWrongEmbeddedFile*'
    'native source byte integrity' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.Build_NativeScriptClosureRejectsHelperMutationAtAuthoredLoadPoint*'
    'native declaration timing' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.Shape_GuardedExecutableDeclarationsRemainCompiledWithoutStartupCommandRegistration*'
    'native declaration closure' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.Shape_ExecutableTimingQualificationDoesNotAdmitOtherSourceInitialization*'
    'native command region execution' = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.Build_HybridNativeScriptRootPreservesGenericCommandRegionsAndCallerBoundary*'
}
$oracleTestPatterns = @(
    'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.'
    'PowerForge.Tests.PowerShellCompilationArtifactHardeningTests.Build_BinaryModuleLanguageModeMatchesPinnedPowerShell76AndInstalledWindowsPowerShell'
)
if ($requirePinnedOracle) {
    $requiredFamilies['Strict streaming filter and map'] = $oracleTestPatterns[0] + 'StrictStreamingFilterAndMapMatchBothPinnedHosts*'
    $requiredFamilies['Strict streaming upstream stop'] = $oracleTestPatterns[0] + 'StrictStreamingTakeStopsUpstreamOnBothPinnedHosts*'
    $requiredFamilies['Strict streaming lifecycle'] = $oracleTestPatterns[0] + 'StrictStreamingFilterAndLifecycleMatchBothPinnedHosts*'
    $requiredFamilies['Strict streaming overflow rejection'] = $oracleTestPatterns[0] + 'StrictStreamingRejectsOverflowThatContinuesOnBothPinnedHosts*'
    $requiredFamilies['Strict streaming boundary rejection'] = $oracleTestPatterns[0] + 'StrictStreamingRejectsUnrepresentedSourceAndOutputEffectsOnBothPinnedHosts*'
    $requiredFamilies['Strict streaming termination'] = $oracleTestPatterns[0] + 'StrictStreamingPreservesPriorOutputAndFailureExitOnBothPinnedHosts*'
    $requiredFamilies['returned and collected native callbacks'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.ReturnedAndCollectedCallbacksPreserveNativeScopeClosureAndFailureOnBothHosts*'
    $requiredFamilies['borrowed invocation objects'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.BorrowedInvocationObjectsPreserveIdentityMutationAndDynamicBindingOnBothHosts*'
    $requiredFamilies['native call closure'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.NativeCalleesPreserveBasicExtraArgumentsAndAdvancedCallerBindingOnBothHosts*'
    $requiredFamilies['delivered native type aliases'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.DeliveredTypeAliasesPreserveNativeRegistrationIdentityAndRecoveryOnBothHosts*'
    $requiredFamilies['native script lifecycle'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.NativeScriptLifecyclePreservesPipelineBindingPartialFailureAndRecoveryOnBothHosts*'
    $requiredFamilies['legacy module root spelling'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.LegacyModuleToProcessManifestPreservesCompiledImportOnBothHosts*'
    $requiredFamilies['script root callback ownership'] = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.Build_HybridNativeScriptRootRetainsModuleOwnedBlockValues*'
    $requiredFamilies['native CLR interop'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.BorrowedDirectoryAndCompletionTypesKeepNativeIdentityOnBothHosts*'
    $requiredFamilies['function-local data classes'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.FunctionLocalDataClassPreservesIdentityAndValidationOnBothHosts*'
    $requiredFamilies['function-local class scope across callbacks'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.FunctionLocalClassReferencesAcrossCallbackBoundaryRetainNativeScopeOnBothHosts*'
    $requiredFamilies['Windows module type metadata'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.DeclaredWindowsModuleSuppliesBorrowedTypeMetadataOnBothHosts*'
    $requiredFamilies['native static member absence and cast receivers'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.LiteralClrReceiversPreserveNativeBindingAndMissingMemberErrorsOnBothHosts*'
    $requiredFamilies['same-block runtime type loads and delegates'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.RuntimeLoadedTypePreservesScopeAndDelegateAssignmentOnBothHosts*'
    $requiredFamilies['locked generic metadata'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.BodyLoadedTypesPreserveNativeMetadataIdentityStateAndBindingOnBothHosts*'
    $requiredFamilies['native multiple assignment'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.NativeMultipleAssignmentPreservesStorageAndCapturedOutputOnBothHosts*'
    $requiredFamilies['native wildcard and capture'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.NativeWildcardSwitchAndCapturedStorageMatchBothHosts*'
    $requiredFamilies['native reference and chained assignment'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.NativeReferencesArrayCastsAndChainedAssignmentsMatchBothHosts*'
    $requiredFamilies['native switch clauses and nested storage'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.NativeSwitchVariablesAndNestedStorageUseAuthoredSemanticsOnBothHosts*'
    $requiredFamilies['native replacement declarations'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.RepeatedRootDeclarationsPreserveImportOrderAndNativeBindingOnBothHosts*'
    $requiredFamilies['literal module export assignments'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.LiteralExportAssignmentsPreserveThePublicSurfaceOnBothHosts*'
    $requiredFamilies['guarded region source context'] = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.HybridGuardedRegion_PreservesUsingTypesInlineParametersAndMixedHostNeighbors*'
    $requiredFamilies['native module load declarations'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.SeparatelyLoadedFunctionsPreserveCommandAvailabilityAndBindingOnBothHosts*'
    $requiredFamilies['module initialized types'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.ModuleInitializedTypesBindAtInvocationOnBothHosts*'
    $requiredFamilies['deferred module clause storage'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.DeferredModuleDeclarationsPreservePrivateStorageAcrossClausesOnBothHosts*'
    $requiredFamilies['late module parameter attributes'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.StartupDeclarationsResolveLateParameterAttributesOnBothHosts*'
    $requiredFamilies['native module parameter storage'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.StartupDeclarationsPreserveRemovableParameterStorageOnBothHosts*'
    $requiredFamilies['native module initializer'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.CommandOnlyModuleInitializerKeepsItsModuleScopeOnBothHosts*'
    $requiredFamilies['module class output metadata'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.ModuleClassRetainsItsMethodsAndOutputTypeIdentityOnBothHosts*'
    $requiredFamilies['dot-sourced type identity'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.DotSourcedClassKeepsItsIdentityAfterTheAuthoredLoadOnBothHosts*'
    $requiredFamilies['module invocation metadata'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.CompiledModuleInitializerRetainsInvocationAndStorageOnBothHosts*'
    $requiredFamilies['module startup declaration order'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.CompiledInitializerDeclaresFunctionsAtTheirAuthoredPositionOnBothHosts*'
    $requiredFamilies['module startup data statements'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.CompiledInitializerBindsDataInItsModuleScopeOnBothHosts*'
    $requiredFamilies['module startup parameters'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.CompiledInitializerKeepsModuleArgumentsAndParameterMetadataOnBothHosts*'
    $requiredFamilies['registered callback handlers'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.ModuleStartupPreservesRegisteredCallbackHandlersOnBothHosts*'
    $requiredFamilies['nested runtime cast constraints'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.NestedRuntimeTypeCastsPreserveOverloadAndErrorIdentityOnBothHosts*'
    $requiredFamilies['observed CLR invocations'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.ObservedClrInvocationsKeepErrorIdentityAndScopeOnBothHosts*'
    $requiredFamilies['transported using variables'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.TransportedScriptBlocksCaptureCallerValuesOnBothHosts*'
    $requiredFamilies['caller loop labels'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.DynamicCallerLoopLabelsPreserveTransfersAndFinallyOnBothHosts*'
    $requiredFamilies['nested indexed storage'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.NestedIndexKeysAndPrivateMutationsUseNativeStorageOnBothHosts*'
    $requiredFamilies['inherited receiver postfix mutation'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.PostfixMemberMutationReadsTheCallerObjectOnBothHosts*'
    $requiredFamilies['terminal Boolean subexpression'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.TerminalBooleanSubexpressionPreservesReturnAndOutputOnBothHosts*'
    $requiredFamilies['native scoped storage'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.NativeScopedAssignmentsAndEnvironmentReadsPreserveOwnershipOnBothHosts*'
    $requiredFamilies['native module requirements'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.NativeModuleRequirementsPreserveLoadBeforeInvocationOnBothHosts*'
    $requiredFamilies['pinned semantic oracle'] = 'PowerForge.Tests.PowerShellCompilationSemanticOracleTests.MinimizedCasesExecuteOnPinnedPowerShell76AndInstalledWindowsPowerShell*'
    $requiredFamilies['pinned binary module language mode'] = $oracleTestPatterns[1] + '*'
}
$excludedRequirements = @()
if ($IsWindows) {
    foreach ($family in $windowsRequiredFamilies.GetEnumerator()) {
        $requiredFamilies[$family.Key] = $family.Value
    }
} else {
    $excludedRequirements = @($windowsRequiredFamilies.GetEnumerator() | Sort-Object Key | ForEach-Object {
        @{
            family = $_.Key
            testPattern = $_.Value
            reason = 'The current workflow fixture requires Windows; no execution qualification is claimed on this host.'
        }
    })
}
@{
    runtimeIdentifier = $RuntimeIdentifier
    hostPlatform = if ($IsWindows) { 'Windows' } elseif ($IsLinux) { 'Linux' } else { 'Other' }
    powerShellVersion = $PSVersionTable.PSVersion.ToString()
    windowsPowerShell51 = if ($IsWindows) { 'selected by numeric artifact tests' } else { 'unavailable; Windows workflow fixtures are excluded or explicitly skipped' }
    maxParallelThreads = $MaxParallelThreads
    lane = $Lane
    performancePolicy = $PerformancePolicy
    phase = $Phase
    requiredFamilies = @($requiredFamilies.Keys | Sort-Object)
    excludedRequirements = $excludedRequirements
} | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $EvidencePath 'host-capabilities.json') -Encoding utf8
$fastPatterns = @(
    'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.CompleteWorkflow_PinnedBinaryToStringPreservesBindingAndOutput'
) + @($requiredFamilies.Values | ForEach-Object { $_.TrimEnd('*') })
if ($requirePinnedOracle) { $fastPatterns += $oracleTestPatterns[0] }
$fastFilter = ($fastPatterns | ForEach-Object { "FullyQualifiedName~$_" }) -join '|'
$filter = if ($Lane -eq 'Full') { 'Category=PowerShellCompilerGate|FullyQualifiedName~PowerShellCompilationCensusTests|FullyQualifiedName~PowerShellCompilationBoundPipelineTests|FullyQualifiedName~PowerShellCompilationFuzzTests|' + $fastFilter } else { $fastFilter }
# Keep the running-test sequence when a subprocess stalls, without retaining large dumps.
$hangDiagnosticTimeout = if ($Lane -eq 'Full') { '115min' } else { '35min' }
$testArguments = @('test', (Join-Path $repositoryRoot 'PowerForge.Tests/PowerForge.Tests.csproj'),
    '-c', 'Release', '--filter', $filter, '--logger', 'console;verbosity=normal',
    '--logger', 'trx;LogFileName=compiler-gate.trx', '--results-directory', $EvidencePath,
    '--blame-hang-timeout', $hangDiagnosticTimeout, '--blame-hang-dump-type', 'none')
if ($NoBuild) { $testArguments += @('--no-build', '--no-restore') }
if ($ArtifactsPath) { $testArguments += @('--artifacts-path', $ArtifactsPath) }
$testArguments += @('--', "xUnit.MaxParallelThreads=$MaxParallelThreads")
Push-Location $repositoryRoot
try {
    $env:POWERFORGE_TEST_CLI_ASSEMBLY_PATH = $cliAssemblyPath
    if ($Phase -ne 'Corpus') {
        & dotnet @testArguments
        if ($LASTEXITCODE -ne 0) { throw "Compiler contract tests failed with exit $LASTEXITCODE." }
    }
    [xml] $testResults = Get-Content -LiteralPath (Join-Path $EvidencePath 'compiler-gate.trx') -Raw
    if ([int] $testResults.TestRun.ResultSummary.Counters.executed -eq 0) { throw 'The compiler gate did not execute any tests.' }
    # Require actual passing coverage for this host's artifact/API and development families in both lanes.
    $passedNames = @($testResults.TestRun.Results.UnitTestResult | Where-Object outcome -eq 'Passed' | ForEach-Object testName)
    foreach ($family in $requiredFamilies.GetEnumerator()) {
        if (-not ($passedNames -like $family.Value)) { throw "The compiler gate is missing passing $($family.Key) tests." }
    }
    if ($requirePinnedOracle) {
        $oracleResults = @($testResults.TestRun.Results.UnitTestResult | Where-Object {
            $_.testName -like "$($oracleTestPatterns[0])*" -or $_.testName -like "$($oracleTestPatterns[1])*"
        })
        $oracleSummary = [ordered]@{
            passed = @($oracleResults | Where-Object outcome -eq 'Passed').Count
            failed = @($oracleResults | Where-Object outcome -eq 'Failed').Count
            skipped = @($oracleResults | Where-Object outcome -eq 'NotExecuted').Count
            pinnedHost = $env:POWERFORGE_PWSH76_PATH
        }
        $oracleSummary | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $EvidencePath 'semantic-oracle.json') -Encoding utf8
        Write-Host "Pinned semantic oracle: $($oracleSummary.passed) passed, $($oracleSummary.failed) failed, $($oracleSummary.skipped) skipped."
        if ($oracleSummary.failed -or $oracleSummary.skipped) { throw 'The pinned semantic oracle must pass without skips.' }
    }
    $moduleWorkflow = 'PowerForge.Tests.PowerShellCompilationArtifactBuilderTests.CompleteWorkflow_PinnedBinaryToStringPreservesBindingAndOutput*'
    if ($IsWindows) {
        foreach ($pattern in @($moduleWorkflow, $requiredFamilies['conditional declaration execution'], $requiredFamilies['project module lifecycle'],
                $requiredFamilies['project module acceptance'], $requiredFamilies['module acceptance source encoding'],
                $requiredFamilies['module acceptance snapshot'], $requiredFamilies['module acceptance timeout'])) {
            foreach ($framework in @('net10.0', 'net472')) {
                $hostCases = @($passedNames | Where-Object { $_ -like $pattern -and $_ -like "*framework: `"$framework`"*" })
                if ($hostCases.Count -eq 0) { throw "The compiler gate is missing a passing $framework generated workflow: $pattern" }
            }
        }
    } elseif (-not ($passedNames -like $moduleWorkflow)) {
        throw 'The compiler gate is missing a passing generated module workflow.'
    }
    if ($Phase -ne 'Contracts') {
        & (Join-Path $repositoryRoot 'Benchmarks/PowerShellCompilation/Corpus/Invoke-PublicCorpus.ps1') `
            -SkipModules -RuntimeIdentifier $RuntimeIdentifier -CliAssemblyPath $cliAssemblyPath -PerformancePolicy $PerformancePolicy `
            -WorkspacePath (Join-Path $EvidencePath 'corpus-workspace') `
            -EvidencePath (Join-Path $EvidencePath 'strict-corpus.json')
        if ($LASTEXITCODE -ne 0) { throw "Strict compiler corpus failed with exit $LASTEXITCODE." }
    }
} finally {
    $env:POWERFORGE_TEST_CLI_ASSEMBLY_PATH = $previousCliPath
    Pop-Location
}
