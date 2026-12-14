using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
using PowerForge.Generated.Runtime;

namespace PowerForge;

/// <summary>Executes a certified Strict executable and converts its typed ABI/output into a schema-3 oracle envelope.</summary>
public sealed class PowerShellCompilationSemanticRuntimeFreeArtifactObserver
{
    private const string ObservationProtocol = "PowerForge.StrictObservation/1";
    private static readonly System.Text.UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private readonly IProcessRunner _processRunner;

    /// <summary>Creates an observer using the default structured process runner.</summary>
    public PowerShellCompilationSemanticRuntimeFreeArtifactObserver()
        : this(new ProcessRunner())
    {
    }

    /// <summary>Creates an observer using an explicit process boundary.</summary>
    public PowerShellCompilationSemanticRuntimeFreeArtifactObserver(IProcessRunner processRunner)
        => _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));

    /// <summary>Executes one runtime-free Strict executable observation.</summary>
    public PowerShellCompilationSemanticOracleEnvelope Observe(
        string profileId,
        PowerShellCompilationBuildResult build,
        IReadOnlyList<string>? arguments = null,
        CultureInfo? culture = null,
        int timeoutSeconds = 120,
        CancellationToken cancellationToken = default)
    {
        if (build is null) throw new ArgumentNullException(nameof(build));
        if (timeoutSeconds <= 0) throw new ArgumentOutOfRangeException(nameof(timeoutSeconds));
        var artifactPath = RequireCertifiedExecutable(profileId, build, out var method);
        var manifest = build.Manifest!;
        culture ??= CultureInfo.GetCultureInfo("en-US");
        RequireObservableOutputContract(method, culture);
        var workingDirectory = Path.GetDirectoryName(artifactPath)
            ?? throw new InvalidOperationException("The Strict executable has no working directory.");
        var request = new ProcessRunRequest(
            artifactPath,
            workingDirectory,
            arguments ?? Array.Empty<string>(),
            TimeSpan.FromSeconds(timeoutSeconds),
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["POWERFORGE_SEMANTIC_OBSERVATION_PROTOCOL"] = ObservationProtocol,
                ["POWERFORGE_SEMANTIC_OBSERVATION_CULTURE"] = culture.Name
            })
        {
            MaxCapturedOutputCharacters = PowerShellCompilationSemanticOracleEnvelopeValidator.MaximumObservationTextCharacters
        };
        var run = _processRunner.RunAsync(request, cancellationToken)
            .GetAwaiter()
            .GetResult();
        if (run.TimedOut)
            throw new TimeoutException($"Runtime-free semantic observation exceeded {timeoutSeconds} seconds.");
        if (run.StandardOutputLimitExceeded || run.StandardErrorLimitExceeded)
            throw new InvalidDataException("Runtime-free semantic observation exceeded the bounded process-output limit.");
        if (run.StdOut is null || run.StdErr is null ||
            run.StdOut.Length > PowerShellCompilationSemanticOracleEnvelopeValidator.MaximumObservationTextCharacters ||
            run.StdErr.Length > PowerShellCompilationSemanticOracleEnvelopeValidator.MaximumObservationTextCharacters)
            throw new InvalidDataException("Runtime-free semantic observation returned null or oversized process output.");

        var encoding = new PowerShellCompilationSemanticEncodingObservation
        {
            ConsoleInput = "utf-8",
            ConsoleOutput = "utf-8",
            ObservationFile = "utf-8"
        };
        PowerShellCompilationSemanticOracleEnvelope envelope;
        var framedLines = SplitLines(run.StdOut);
        var authoredExit = framedLines.LastOrDefault()?.StartsWith(AuthoredExitFramePrefix, StringComparison.Ordinal) == true;
        if (run.ExitCode == 0 || authoredExit)
        {
            envelope = CreateFramedEnvelope(
                profileId,
                ParseFramedOutput(framedLines, method, authoredExit),
                culture,
                run.ExitCode,
                encoding);
        }
        else
        {
            envelope = PowerShellCompilationSemanticRuntimeFreeObserver.Observe(
                profileId,
                PowerShellCompilationSemanticExecutionSurface.Strict,
                value: null,
                culture: culture,
                exitCode: run.ExitCode,
                encoding: encoding);
        }
        if (run.ExitCode != 0 && !authoredExit)
        {
            var message = string.IsNullOrWhiteSpace(run.StdErr) ? $"Strict executable exited with code {run.ExitCode}." : run.StdErr.Trim();
            envelope.Errors = new[] { message };
            envelope.ErrorRecords = new[]
            {
                new PowerShellCompilationSemanticErrorObservation
                {
                    Sequence = 1,
                    Message = message,
                    FullyQualifiedErrorId = "PowerForge.StrictExecutable.ExitCode",
                    Category = "NotSpecified",
                    ExceptionTypeName = typeof(InvalidOperationException).FullName!,
                    IsTerminating = true
                }
            };
        }
        else if (!string.IsNullOrWhiteSpace(run.StdErr))
        {
            var message = run.StdErr.Trim();
            var sequence = envelope.Success.Select(static record => record.Sequence)
                .Concat(envelope.StreamRecords.Select(static record => record.Sequence))
                .Concat(envelope.ErrorRecords.Select(static record => record.Sequence)).DefaultIfEmpty(0).Max() + 1;
            // A separate stderr pipe does not establish its position among stdout frames.
            envelope.Errors = envelope.Errors.Append(message).ToArray();
            envelope.ErrorRecords = envelope.ErrorRecords.Append(new PowerShellCompilationSemanticErrorObservation
            {
                Sequence = sequence,
                Message = message,
                FullyQualifiedErrorId = "PowerForge.StrictExecutable.StandardError",
                Category = "NotSpecified",
                ExceptionTypeName = typeof(InvalidOperationException).FullName!,
                IsTerminating = false
            }).ToArray();
            PowerShellCompilationSemanticOracleEnvelopeValidator.Validate(envelope, profileId);
        }
        return envelope;
    }

    private static string RequireCertifiedExecutable(
        string profileId,
        PowerShellCompilationBuildResult build,
        out PowerShellCompilationAbiMethod entryPoint)
    {
        if (!build.Succeeded || string.IsNullOrWhiteSpace(build.ArtifactPath) || build.Manifest is null)
            throw new InvalidOperationException("A successful Strict build result is required for runtime-free observation.");
        var manifest = build.Manifest;
        if (manifest.Kind != PowerShellCompilationArtifactKind.Executable || manifest.Mode != PowerShellCompilationMode.Strict)
            throw new InvalidOperationException("Runtime-free artifact observation requires a Strict executable.");
        if (manifest.RequiresPowerShellRuntime || manifest.UsesPowerShellRuntimeFallback || manifest.ContainsEmbeddedPowerShellSource ||
            manifest.AllowsPowerShellRuntimeEvaluation || !manifest.DependencyClosureVerified || manifest.SemanticProfile?.RuntimeFree != true)
            throw new InvalidOperationException("The executable is not certified as a complete runtime-free Strict artifact.");
        PowerShellCompilationArtifactEvidence.Validate(manifest);
        var target = PowerShellCompilationTargetContractService.Normalize(
            manifest.TargetContract ?? throw new InvalidOperationException("The Strict executable has no canonical target contract."));
        if (!target.SemanticProfileId.Equals(profileId, StringComparison.Ordinal) ||
            target.ArtifactKind != manifest.Kind || target.Mode != manifest.Mode || target.AllowsPowerShellRuntimeEvaluation)
            throw new InvalidOperationException("The Strict executable target contract does not match the selected semantic profile or manifest.");
        var path = Path.GetFullPath(build.ArtifactPath!);
        if (!File.Exists(path))
            throw new FileNotFoundException("The Strict executable artifact was not found.", path);
        if (!PowerShellCompilationPathSafety.PathEquals(path, manifest.ArtifactPath))
            throw new InvalidOperationException("The Strict executable path differs from its compiler manifest.");
        ValidateArtifactInventory(path, manifest);
        entryPoint = SelectEntryPoint(manifest.PublicAbi);
        ValidateEmbeddedPublicAbi(manifest, manifest.PublicAbi!.Sha256);
        return path;
    }

    internal static PowerShellCompilationAbiMethod SelectEntryPoint(PowerShellCompilationAbiManifest? publicAbi)
    {
        ValidateCanonicalPublicAbi(publicAbi);
        var entries = publicAbi?.Methods
            .Where(static method =>
                method.ClrName.Equals("Invoke", StringComparison.Ordinal) &&
                method.PowerShellName.Equals("<script>", StringComparison.Ordinal))
            .ToArray() ?? Array.Empty<PowerShellCompilationAbiMethod>();
        return entries.Length == 1
            ? entries[0]
            : throw new InvalidOperationException(
                "A Strict executable observation requires exactly one compiler-generated '<script>' ABI method named 'Invoke'.");
    }

    private static void ValidateCanonicalPublicAbi(PowerShellCompilationAbiManifest? publicAbi)
    {
        if (publicAbi is null || publicAbi.Methods is null || publicAbi.Methods.Any(static method => method is null))
            throw new InvalidOperationException("A Strict executable observation requires a complete public ABI manifest.");
        string computed;
        try
        {
            computed = PowerShellCompilationAbiBuilder.ComputeSha256(
                PowerShellCompilationAbiBuilder.GetNormalizedText(publicAbi));
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or NullReferenceException)
        {
            throw new InvalidOperationException("The Strict executable public ABI manifest is malformed.", exception);
        }
        if (!computed.Equals(publicAbi.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The Strict executable public ABI manifest failed its canonical hash check.");
    }

    internal static void ValidateEmbeddedPublicAbi(PowerShellCompilationArtifactManifest manifest, string expectedSha256)
    {
        var values = (manifest.Files ?? Array.Empty<PowerShellCompilationArtifactFile>())
            .Where(static file => file is not null &&
                                  (Path.GetExtension(file.Path).Equals(".dll", StringComparison.OrdinalIgnoreCase) ||
                                   Path.GetExtension(file.Path).Equals(".exe", StringComparison.OrdinalIgnoreCase)))
            .SelectMany(static file => ReadAssemblyMetadataValues(file.Path, "PowerForge.PublicAbiSha256"))
            .ToArray();
        if (values.Length != 1 || !values[0].Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "The Strict executable public ABI hash is missing, ambiguous, or differs from its embedded assembly metadata.");
    }

    private static IEnumerable<string> ReadAssemblyMetadataValues(string path, string key)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream, PEStreamOptions.LeaveOpen);
        if (!pe.HasMetadata) yield break;
        var reader = pe.GetMetadataReader();
        if (!reader.IsAssembly) yield break;
        foreach (var handle in reader.GetAssemblyDefinition().GetCustomAttributes())
        {
            var attribute = reader.GetCustomAttribute(handle);
            if (!GetAttributeTypeName(reader, attribute.Constructor)
                    .Equals("System.Reflection.AssemblyMetadataAttribute", StringComparison.Ordinal))
                continue;
            var blob = reader.GetBlobReader(attribute.Value);
            if (blob.ReadUInt16() != 1) continue;
            var attributeKey = blob.ReadSerializedString();
            var attributeValue = blob.ReadSerializedString();
            if (key.Equals(attributeKey, StringComparison.Ordinal) && attributeValue is not null)
                yield return attributeValue;
        }
    }

    private static string GetAttributeTypeName(MetadataReader reader, EntityHandle constructor)
    {
        var type = constructor.Kind switch
        {
            HandleKind.MemberReference => reader.GetMemberReference((MemberReferenceHandle)constructor).Parent,
            HandleKind.MethodDefinition => reader.GetMethodDefinition((MethodDefinitionHandle)constructor).GetDeclaringType(),
            _ => default
        };
        return type.Kind switch
        {
            HandleKind.TypeReference => GetTypeName(reader, reader.GetTypeReference((TypeReferenceHandle)type)),
            HandleKind.TypeDefinition => GetTypeName(reader, reader.GetTypeDefinition((TypeDefinitionHandle)type)),
            _ => string.Empty
        };
    }

    private static string GetTypeName(MetadataReader reader, TypeReference type)
        => reader.GetString(type.Namespace) + "." + reader.GetString(type.Name);

    private static string GetTypeName(MetadataReader reader, TypeDefinition type)
        => reader.GetString(type.Namespace) + "." + reader.GetString(type.Name);

    private static void ValidateArtifactInventory(string artifactPath, PowerShellCompilationArtifactManifest manifest)
    {
        var root = Path.GetDirectoryName(artifactPath)
            ?? throw new InvalidOperationException("The Strict executable has no artifact root.");
        PowerShellCompilationPathSafety.EnsureNoLinksFromFileSystemRoot(root, "The Strict executable artifact root traverses a symbolic link or junction.");
        var files = manifest.Files ?? Array.Empty<PowerShellCompilationArtifactFile>();
        if (files.Length == 0) throw new InvalidOperationException("The Strict executable manifest records no artifact inventory.");
        var paths = new HashSet<string>(PowerShellCompilationPathSafety.PathComparer);
        PowerShellCompilationArtifactFile? primary = null;
        foreach (var file in files)
        {
            if (file is null || string.IsNullOrWhiteSpace(file.Path))
                throw new InvalidOperationException("The Strict executable manifest contains incomplete artifact-file evidence.");
            var path = Path.GetFullPath(file.Path);
            if (!File.Exists(path)) throw new FileNotFoundException("A Strict executable artifact file is missing.", path);
            PowerShellCompilationPathSafety.EnsureNoLinksFromFileSystemRoot(path, "A Strict executable artifact file traverses a symbolic link or junction.");
            if (!paths.Add(path)) throw new InvalidOperationException($"The Strict executable manifest repeats artifact file '{path}'.");
            var info = new FileInfo(path);
            var hash = ComputeSha256(path);
            if (info.Length != file.SizeBytes || !hash.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Strict executable artifact file '{path}' differs from its compiler evidence.");
            if (PowerShellCompilationPathSafety.PathEquals(path, artifactPath)) primary = file;
        }
        if (primary is null) throw new InvalidOperationException("The Strict executable is absent from its authenticated artifact inventory.");
        if (!primary.Sha256.Equals(manifest.ArtifactSha256, StringComparison.OrdinalIgnoreCase) ||
            primary.SizeBytes != manifest.ArtifactSizeBytes)
            throw new InvalidOperationException("The Strict executable primary artifact identity differs from its compiler manifest.");
    }

    internal static void RequireObservableOutputContract(PowerShellCompilationAbiMethod method, CultureInfo culture)
    {
        _ = culture;
        var cardinality = method.OutputCardinality;
        var closedTypes = method.ClosedSuccessRecordTypes;
        if (closedTypes.Length != 0 &&
            (!cardinality.Equals("Collection", StringComparison.OrdinalIgnoreCase) || method.CollectionElementType != typeof(object).FullName ||
             closedTypes.Length < 2 || closedTypes.Distinct(StringComparer.Ordinal).Count() != closedTypes.Length ||
             closedTypes.Any(type => !IsFramedScalarType(type) && type != typeof(PowerShellStrictProjectionRecord).FullName)))
            throw new InvalidOperationException("The Strict executable ABI declares an invalid closed success-record contract.");
        if (cardinality.Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            if (method.OutputValueStates.Length != 0 || method.CanProduceNull || method.Nullable)
                throw new InvalidOperationException("No-output ABI evidence is internally contradictory.");
            return;
        }
        if (!cardinality.Equals("Scalar", StringComparison.OrdinalIgnoreCase) &&
            !cardinality.Equals("Collection", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Unsupported Strict executable ABI cardinality '{cardinality}'.");
        if (method.OutputValueStates.Length == 0 ||
            method.OutputValueStates.Any(static state => state is not "Known" and not "Unknown" and not "Null"))
            throw new InvalidOperationException(
                $"The framed Strict observation protocol does not support ABI states [{string.Join(",", method.OutputValueStates)}].");
        if (method.OutputValueStates.Contains("Null", StringComparer.Ordinal) && !method.CanProduceNull && !method.Nullable)
            throw new InvalidOperationException("The Strict executable ABI reports a null output state without a nullable contract.");
        var typeName = cardinality.Equals("Collection", StringComparison.OrdinalIgnoreCase)
            ? method.CollectionElementType
            : method.ReturnType;
        var nullOnly = typeName == typeof(object).FullName &&
            method.OutputValueStates.All(static state => state == "Null");
        if (!IsFramedScalarType(typeName) && !nullOnly && closedTypes.Length == 0 && typeName != typeof(PowerShellStrictProjectionRecord).FullName)
            throw new InvalidOperationException($"The framed Strict observation protocol does not support ABI type '{typeName}'.");
    }

    internal static bool IsFramedScalarType(string typeName)
    {
        typeName = GetFramedScalarTypeName(typeName);
        return typeName is "System.Boolean" or "System.Byte" or "System.SByte" or "System.Int16" or
            "System.UInt16" or "System.Int32" or "System.UInt32" or "System.Int64" or "System.UInt64" or
            "System.Single" or "System.Double" or "System.Decimal" or "System.Char" or "System.String";
    }

    private static string ComputeSha256(string path)
    {
        using var stream = File.OpenRead(path);
        using var algorithm = SHA256.Create();
        return string.Concat(algorithm.ComputeHash(stream)
            .Select(static value => value.ToString("x2", CultureInfo.InvariantCulture)));
    }

    private static string AuthoredExitFramePrefix { get; } =
        ObservationProtocol + "|END|" + Convert.ToBase64String(StrictUtf8.GetBytes("Exit")) + "|";

    private static ParsedFramedObservation ParseFramedOutput(
        string[] lines,
        PowerShellCompilationAbiMethod method,
        bool authoredExit)
    {
        if (lines.Length < 2)
            throw new InvalidDataException("The Strict executable did not emit a complete framed semantic observation.");
        var begin = ParseFrame(lines[0]);
        var end = ParseFrame(lines[lines.Length - 1]);
        if (begin.State != "BEGIN" || begin.TypeName.Length != 0 || begin.Value.Length != 0)
            throw new InvalidDataException("The Strict semantic observation has an invalid begin frame.");
        if (end.State != "END" || end.TypeName != (authoredExit ? "Exit" : string.Empty) ||
            !int.TryParse(end.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var declaredCount) || declaredCount < 0)
            throw new InvalidDataException("The Strict semantic observation has an invalid end frame.");
        var frames = lines.Skip(1).Take(lines.Length - 2).Select(ParseFrame).ToArray();
        if (declaredCount != frames.Length)
            throw new InvalidDataException("The Strict semantic observation frame count is inconsistent.");
        if (declaredCount > PowerShellCompilationSemanticOracleEnvelopeValidator.MaximumObservationItems)
            throw new InvalidDataException("The Strict executable exceeded the bounded observation cardinality.");

        var indexedFrames = frames.Select(static (frame, index) => (Frame: frame, Sequence: index + 1)).ToArray();
        var successFrames = indexedFrames.Where(static item => item.Frame.State is "VALUE" or "NULL" or "ROW").ToArray();
        var streamRecords = new List<PowerShellCompilationSemanticStreamObservation>();
        var errors = new List<string>();
        var errorRecords = new List<PowerShellCompilationSemanticErrorObservation>();
        var information = new List<string>();
        var warnings = new List<string>();
        var verbose = new List<string>();
        var debug = new List<string>();
        foreach (var item in indexedFrames.Where(static item => item.Frame.State is not ("VALUE" or "NULL" or "ROW")))
        {
            var frame = item.Frame;
            var nonSuccessSequence = item.Sequence;
            if (frame.State == "ERROR" && frame.TypeName == "Error")
            {
                errors.Add(frame.Value);
                errorRecords.Add(new PowerShellCompilationSemanticErrorObservation
                {
                    Sequence = nonSuccessSequence,
                    Message = frame.Value,
                    FullyQualifiedErrorId = "PowerForge.CompiledCommandError",
                    Category = "NotSpecified",
                    ExceptionTypeName = typeof(InvalidOperationException).FullName!,
                    IsTerminating = false
                });
                continue;
            }
            if (frame.State != "STREAM" || frame.TypeName is not ("Verbose" or "Debug" or "Warning" or "Information" or "Host"))
                throw new InvalidDataException("The Strict executable emitted an unknown semantic stream frame.");

            var streamName = frame.TypeName == "Host" ? "Information" : frame.TypeName;
            var tags = frame.TypeName == "Host" ? new[] { "PSHOST" } : Array.Empty<string>();
            streamRecords.Add(new PowerShellCompilationSemanticStreamObservation
            {
                Sequence = nonSuccessSequence,
                Stream = streamName,
                Message = frame.Value,
                TypeName = "System.Management.Automation." + streamName + "Record",
                Tags = tags
            });
            switch (frame.TypeName)
            {
                case "Verbose": verbose.Add(frame.Value); break;
                case "Debug": debug.Add(frame.Value); break;
                case "Warning": warnings.Add(frame.Value); break;
                case "Information":
                case "Host": information.Add(frame.Value); break;
            }
        }

        var cardinality = method.OutputCardinality;
        if (cardinality.Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            if (successFrames.Length != 0)
                throw new InvalidDataException("The Strict executable emitted success output contrary to its ABI cardinality.");
        }
        else if (cardinality.Equals("Scalar", StringComparison.OrdinalIgnoreCase) &&
            (successFrames.Length > 1 || successFrames.Length == 0 && !authoredExit))
            throw new InvalidDataException($"The Strict executable emitted {successFrames.Length} framed values for a scalar ABI result.");
        else if (!cardinality.Equals("Scalar", StringComparison.OrdinalIgnoreCase) &&
            !cardinality.Equals("Collection", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Unsupported Strict executable ABI cardinality '{cardinality}'.");

        var expectedType = cardinality.Equals("Collection", StringComparison.OrdinalIgnoreCase)
            ? method.CollectionElementType
            : method.ReturnType;
        if (successFrames.Length > 0)
            expectedType = GetFramedScalarTypeName(expectedType);
        var expectedTypes = method.ClosedSuccessRecordTypes.Length == 0
            ? new[] { expectedType } : method.ClosedSuccessRecordTypes.Select(GetFramedScalarTypeName).ToArray();
        var result = new PowerShellCompilationSemanticValueObservation[successFrames.Length];
        for (var index = 0; index < successFrames.Length; index++)
        {
            var item = successFrames[index];
            var frame = item.Frame;
            if (frame.State == "ROW")
            {
                if (!expectedTypes.Contains(typeof(PowerShellStrictProjectionRecord).FullName!, StringComparer.Ordinal) ||
                    frame.TypeName != PowerShellStrictProjectionRecord.ProjectedTypeName)
                    throw new InvalidDataException("The Strict executable emitted a projected record outside its ABI contract.");
                result[index] = ReadProjectedRecord(item.Sequence, frame.Value);
                continue;
            }
            if (frame.State == "NULL")
            {
                if (frame.TypeName.Length != 0 || frame.Value.Length != 0 || !method.CanProduceNull && !method.Nullable)
                    throw new InvalidDataException("The Strict executable emitted a null frame contrary to its ABI contract.");
                result[index] = new PowerShellCompilationSemanticValueObservation
                {
                    Sequence = item.Sequence,
                    IsNull = true,
                    ValueState = "Null",
                    EnumerationState = "Scalar"
                };
                continue;
            }
            if (frame.State != "VALUE" || !IsFramedScalarType(frame.TypeName) ||
                !expectedTypes.Contains(frame.TypeName, StringComparer.Ordinal))
                throw new InvalidDataException(
                    $"The Strict executable emitted framed type '{frame.TypeName}' for ABI type '{expectedType}'.");
            result[index] = new PowerShellCompilationSemanticValueObservation
            {
                Sequence = item.Sequence,
                Value = frame.Value,
                TypeName = frame.TypeName,
                ValueState = "Value",
                EnumerationState = "Scalar"
            };
        }
        return new ParsedFramedObservation(
            result,
            information.ToArray(),
            warnings.ToArray(),
            verbose.ToArray(),
            debug.ToArray(),
            streamRecords.ToArray(),
            errors.ToArray(),
            errorRecords.ToArray());
    }

    private static PowerShellCompilationSemanticValueObservation ReadProjectedRecord(int sequence, string payload)
    {
        using var document = JsonDocument.Parse(payload);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("The Strict executable emitted a non-object projection payload.");
        var properties = document.RootElement.EnumerateObject().ToArray();
        if (properties.Length is < 1 or > 4 ||
            properties.Any(static property => property.Name.Length == 0 ||
                property.Value.ValueKind is not (JsonValueKind.String or JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null) &&
                !(property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt32(out _))) ||
            properties.Select(static property => property.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != properties.Length)
            throw new InvalidDataException("The Strict executable emitted invalid projected properties.");
        return new PowerShellCompilationSemanticValueObservation
        {
            Sequence = sequence,
            TypeName = PowerShellStrictProjectionRecord.ProjectedTypeName,
            Properties = properties.Select(static property => new PowerShellCompilationSemanticPropertyObservation
            {
                Name = property.Name,
                Value = property.Value.ToString(),
                IsNull = property.Value.ValueKind == JsonValueKind.Null,
                ValueState = property.Value.ValueKind == JsonValueKind.Null ? "Null" : "Value",
                TypeName = property.Value.ValueKind switch
                {
                    JsonValueKind.Number => typeof(int).FullName!,
                    JsonValueKind.True or JsonValueKind.False => typeof(bool).FullName!,
                    JsonValueKind.Null => string.Empty,
                    _ => typeof(string).FullName!
                }
            }).ToArray()
        };
    }

    private static string GetFramedScalarTypeName(string typeName)
    {
        const string nullablePrefix = "System.Nullable`1[[";
        if (!typeName.StartsWith(nullablePrefix, StringComparison.Ordinal))
            return typeName;
        var separator = typeName.IndexOf(',', nullablePrefix.Length);
        if (separator <= nullablePrefix.Length)
            throw new InvalidDataException($"The Strict executable ABI contains malformed nullable type '{typeName}'.");
        return typeName.Substring(nullablePrefix.Length, separator - nullablePrefix.Length);
    }

    private static SemanticFrame ParseFrame(string line)
    {
        var fields = line.Split('|');
        if (fields.Length != 4 || !fields[0].Equals(ObservationProtocol, StringComparison.Ordinal))
            throw new InvalidDataException("The Strict executable emitted an invalid semantic observation frame.");
        return new SemanticFrame(fields[1], DecodeFramePayload(fields[2]), DecodeFramePayload(fields[3]));
    }

    private static string DecodeFramePayload(string payload)
    {
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(payload);
        }
        catch (FormatException exception)
        {
            throw new InvalidDataException("The Strict semantic observation contains invalid base64 payload.", exception);
        }
        string value;
        try
        {
            value = StrictUtf8.GetString(bytes);
        }
        catch (System.Text.DecoderFallbackException exception)
        {
            throw new InvalidDataException("The Strict semantic observation contains invalid UTF-8 payload.", exception);
        }
        if (value.Length > PowerShellCompilationSemanticOracleEnvelopeValidator.MaximumObservationTextCharacters)
            throw new InvalidDataException("The Strict semantic observation contains an oversized frame payload.");
        return value;
    }

    private static PowerShellCompilationSemanticOracleEnvelope CreateFramedEnvelope(
        string profileId,
        ParsedFramedObservation observation,
        CultureInfo culture,
        int exitCode,
        PowerShellCompilationSemanticEncodingObservation encoding)
    {
        var envelope = new PowerShellCompilationSemanticOracleEnvelope
        {
            ProfileId = profileId,
            ExecutionSurface = PowerShellCompilationSemanticExecutionSurface.Strict.ToString(),
            OperatingSystem = GetOperatingSystem(),
            Architecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
            Culture = culture.Name,
            Success = observation.Success,
            SuccessState = observation.Success.Length == 0 ? "NoOutput" : "Output",
            Information = observation.Information,
            Warnings = observation.Warnings,
            Verbose = observation.Verbose,
            Debug = observation.Debug,
            StreamRecords = observation.StreamRecords,
            Errors = observation.Errors,
            ErrorRecords = observation.ErrorRecords,
            ExitCode = exitCode,
            Encoding = encoding,
            ProcessState = new PowerShellCompilationSemanticProcessStateObservation(),
            ProcessEffects = Array.Empty<PowerShellCompilationSemanticProcessEffectObservation>()
        };
        PowerShellCompilationSemanticOracleEnvelopeValidator.Validate(envelope, profileId);
        return envelope;
    }

    private static string GetOperatingSystem()
    {
        if (System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows)) return "Windows";
        if (System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Linux)) return "Linux";
        if (System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.OSX)) return "macOS";
        return "Unknown";
    }

    private static string[] SplitLines(string value)
    {
        if (string.IsNullOrEmpty(value))
            return Array.Empty<string>();
        var normalized = value.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Split('\n');
        return lines.Length > 0 && lines[lines.Length - 1].Length == 0 ? lines.Take(lines.Length - 1).ToArray() : lines;
    }

    private sealed record SemanticFrame(string State, string TypeName, string Value);

    private sealed record ParsedFramedObservation(
        PowerShellCompilationSemanticValueObservation[] Success,
        string[] Information,
        string[] Warnings,
        string[] Verbose,
        string[] Debug,
        PowerShellCompilationSemanticStreamObservation[] StreamRecords,
        string[] Errors,
        PowerShellCompilationSemanticErrorObservation[] ErrorRecords);
}
