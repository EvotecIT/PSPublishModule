using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;

namespace PowerForge;

/// <summary>
/// Writes external help in MAML XML format (<c>en-US\ModuleName-help.xml</c>).
/// </summary>
internal sealed class MamlHelpWriter
{
    private const string MshNs = "http://msh";
    private const string MamlNs = "http://schemas.microsoft.com/maml/2004/10";
    private const string CommandNs = "http://schemas.microsoft.com/maml/dev/command/2004/10";
    private const string DevNs = "http://schemas.microsoft.com/maml/dev/2004/10";
    private const string MsHelpNs = "http://msdn.microsoft.com/mshelp";

    public string WriteExternalHelpFile(
        DocumentationExtractionPayload payload,
        string moduleName,
        string outputDirectory,
        string? outputFileName = null,
        Action<int, int, string>? progress = null,
        bool preserveExistingTopics = false)
    {
        if (payload is null) throw new ArgumentNullException(nameof(payload));
        if (string.IsNullOrWhiteSpace(moduleName)) throw new ArgumentException("ModuleName is required.", nameof(moduleName));
        if (string.IsNullOrWhiteSpace(outputDirectory)) throw new ArgumentException("OutputDirectory is required.", nameof(outputDirectory));

        Directory.CreateDirectory(outputDirectory);

        var fileName = string.IsNullOrWhiteSpace(outputFileName)
            ? $"{moduleName}-help.xml"
            : outputFileName!.Trim();

        var path = Path.Combine(outputDirectory, fileName);

        var settings = new XmlWriterSettings
        {
            Indent = true,
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            OmitXmlDeclaration = false,
            NewLineChars = "\r\n",
            NewLineHandling = NewLineHandling.Entitize
        };
        var commands = (payload.Commands ?? Enumerable.Empty<DocumentationCommandHelp>())
            .Where(c => c is not null && !string.IsNullOrWhiteSpace(c.Name))
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (preserveExistingTopics && File.Exists(path))
        {
            MergeExternalHelp(path, commands, settings, progress);
            return path;
        }

        using (var stream = File.Create(path))
        using (var writer = XmlWriter.Create(stream, settings))
        {
            writer.WriteStartDocument();
            writer.WriteStartElement("helpItems", MshNs);
            writer.WriteAttributeString("schema", "maml");

            WriteCommands(writer, commands, progress);

            writer.WriteEndElement(); // helpItems
            writer.WriteEndDocument();
        }

        NormalizeGeneratedTextFile(path);
        return path;
    }

    private static void MergeExternalHelp(string path, DocumentationCommandHelp[] commands, XmlWriterSettings settings,
        Action<int, int, string>? progress)
    {
        var document = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        using (var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
            document.Load(reader);
        if (document.DocumentElement is not { LocalName: "helpItems" } root)
            throw new InvalidOperationException($"Existing external help '{path}' must have a helpItems root.");

        var existing = root.ChildNodes.OfType<XmlElement>()
            .Where(static element => element.LocalName == "command" && element.NamespaceURI == CommandNs)
            .Select(static element => element["details", CommandNs]?["name", CommandNs]?.InnerText.Trim())
            .OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var additions = commands.Where(command => existing.Add(command.Name.Trim())).ToArray();
        if (additions.Length == 0) return;

        using (var writer = root.CreateNavigator()!.AppendChild())
            WriteCommands(writer, additions, progress);
        using (var writer = XmlWriter.Create(path, settings))
            document.Save(writer);
    }

    private static void WriteCommands(XmlWriter writer, DocumentationCommandHelp[] commands, Action<int, int, string>? progress)
    {
        for (var index = 0; index < commands.Length; index++)
        {
            progress?.Invoke(index + 1, commands.Length, commands[index].Name.Trim());
            WriteCommand(writer, commands[index]);
        }
    }

    private static void WriteCommand(XmlWriter writer, DocumentationCommandHelp cmd)
    {
        var name = cmd.Name.Trim();
        var (verb, noun) = SplitVerbNoun(name);

        writer.WriteStartElement("command", "command", CommandNs);
        writer.WriteAttributeString("xmlns", "maml", null, MamlNs);
        writer.WriteAttributeString("xmlns", "dev", null, DevNs);
        writer.WriteAttributeString("xmlns", "MSHelp", null, MsHelpNs);

        writer.WriteStartElement("command", "details", CommandNs);
        writer.WriteElementString("command", "name", CommandNs, name);
        writer.WriteElementString("command", "verb", CommandNs, verb);
        writer.WriteElementString("command", "noun", CommandNs, noun);
        writer.WriteStartElement("maml", "description", MamlNs);
        WriteParas(writer, Coalesce(cmd.Synopsis, cmd.Description));
        writer.WriteEndElement(); // maml:description
        writer.WriteEndElement(); // command:details

        writer.WriteStartElement("maml", "description", MamlNs);
        WriteParas(writer, string.IsNullOrWhiteSpace(cmd.Description) ? cmd.Synopsis : cmd.Description);
        writer.WriteEndElement(); // maml:description

        WriteSyntax(writer, name, cmd);
        WriteParameters(writer, cmd);
        WriteInputs(writer, cmd);
        WriteOutputs(writer, cmd);

        WriteNotes(writer, cmd);

        WriteExamples(writer, cmd);
        WriteRelatedLinks(writer, cmd);

        writer.WriteEndElement(); // command:command
    }

    private static void WriteSyntax(XmlWriter writer, string commandName, DocumentationCommandHelp cmd)
    {
        writer.WriteStartElement("command", "syntax", CommandNs);

        var syntaxSets = (cmd.Syntax ?? Enumerable.Empty<DocumentationSyntaxHelp>())
            .Where(s => s is not null && !string.IsNullOrWhiteSpace(s.Name))
            .ToArray();

        if (syntaxSets.Length == 0)
        {
            if (!cmd.SuppressSyntheticSyntax)
                WriteSyntaxItem(writer, commandName, setName: null, cmd.Parameters);
            writer.WriteEndElement(); // syntax
            return;
        }

        foreach (var set in syntaxSets)
        {
            var setName = set.Name;
            var parameters = (cmd.Parameters ?? Enumerable.Empty<DocumentationParameterHelp>())
                .Where(p => set.ParameterNames is null ? ParameterInSet(p, setName) : set.ParameterNames.Contains(p.Name, StringComparer.OrdinalIgnoreCase))
                .ToArray();
            WriteSyntaxItem(writer, commandName, setName, parameters, set.Text,
                cmd.SupportsShouldProcess ? set.ParameterNames : null);
        }

        writer.WriteEndElement(); // syntax
    }

    private static void WriteSyntaxItem(
        XmlWriter writer,
        string commandName,
        string? setName,
        IEnumerable<DocumentationParameterHelp>? parameters,
        string? syntaxText = null,
        IReadOnlyCollection<string>? parameterNames = null)
    {
        writer.WriteStartElement("command", "syntaxItem", CommandNs);
        if (setName is not null)
        {
            if (setName.Length > 0)
                writer.WriteAttributeString("parameterSetName", setName);
        }
        writer.WriteElementString("maml", "name", MamlNs, commandName);

        var documented = (parameters ?? Enumerable.Empty<DocumentationParameterHelp>())
            .Where(p => p is not null && !string.IsNullOrWhiteSpace(p.Name))
            .ToArray();
        foreach (var p in documented)
            WriteParameter(writer, p, includeParameterValue: true, setName: setName, syntaxText: syntaxText);

        // PowerShell lists these switches only on commands that support ShouldProcess.
        // Parameter details omit common parameters, so recover these two from the syntax set.
        WriteShouldProcessSwitch("WhatIf", "Shows what would happen if the command runs.");
        WriteShouldProcessSwitch("Confirm", "Prompts for confirmation before running the command.");

        writer.WriteEndElement(); // syntaxItem

        void WriteShouldProcessSwitch(string name, string description)
        {
            if (parameterNames?.Contains(name, StringComparer.OrdinalIgnoreCase) != true ||
                documented.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
                return;

            WriteParameter(writer, new DocumentationParameterHelp
            {
                Name = name,
                Type = "SwitchParameter",
                Position = "Named",
                Description = description
            }, includeParameterValue: false);
        }
    }

    private static void WriteParameters(XmlWriter writer, DocumentationCommandHelp cmd)
    {
        writer.WriteStartElement("command", "parameters", CommandNs);

        foreach (var p in (cmd.Parameters ?? Enumerable.Empty<DocumentationParameterHelp>())
                     .Where(p => p is not null && !string.IsNullOrWhiteSpace(p.Name)))
        {
            WriteParameter(writer, p, includeParameterValue: true);
        }

        writer.WriteEndElement(); // parameters
    }

    private static void WriteInputs(XmlWriter writer, DocumentationCommandHelp cmd)
    {
        var inputs = (cmd.Inputs ?? Enumerable.Empty<DocumentationTypeHelp>())
            .Where(t => t is not null && (!string.IsNullOrWhiteSpace(t.Name) || !string.IsNullOrWhiteSpace(t.Description)))
            .ToArray();

        if (inputs.Length == 0)
        {
            writer.WriteStartElement("command", "inputTypes", CommandNs);
            writer.WriteEndElement();
            return;
        }

        writer.WriteStartElement("command", "inputTypes", CommandNs);
        foreach (var t in inputs)
        {
            writer.WriteStartElement("command", "inputType", CommandNs);
            WriteTypeWithDescription(writer, t, preserveBoundaryLineBreaks: false);
            writer.WriteEndElement(); // inputType
        }
        writer.WriteEndElement(); // inputTypes
    }

    private static void WriteOutputs(XmlWriter writer, DocumentationCommandHelp cmd)
    {
        var outputs = (cmd.Outputs ?? Enumerable.Empty<DocumentationTypeHelp>())
            .Where(t => t is not null && (!string.IsNullOrWhiteSpace(t.Name) || !string.IsNullOrWhiteSpace(t.Description)))
            .ToArray();

        if (outputs.Length == 0)
        {
            writer.WriteStartElement("command", "returnValues", CommandNs);
            writer.WriteEndElement();
            return;
        }

        writer.WriteStartElement("command", "returnValues", CommandNs);
        foreach (var t in outputs)
        {
            writer.WriteStartElement("command", "returnValue", CommandNs);
            WriteTypeWithDescription(writer, t, preserveBoundaryLineBreaks: true);
            writer.WriteEndElement(); // returnValue
        }
        writer.WriteEndElement(); // returnValues
    }

    private static void WriteExamples(XmlWriter writer, DocumentationCommandHelp cmd)
    {
        var examples = (cmd.Examples ?? Enumerable.Empty<DocumentationExampleHelp>())
            .Where(e => e is not null && (!string.IsNullOrWhiteSpace(e.Code) || !string.IsNullOrWhiteSpace(e.Title) || !string.IsNullOrWhiteSpace(e.Introduction) || !string.IsNullOrWhiteSpace(e.Remarks)))
            .ToArray();

        if (examples.Length == 0)
        {
            writer.WriteStartElement("command", "examples", CommandNs);
            writer.WriteEndElement();
            return;
        }

        writer.WriteStartElement("command", "examples", CommandNs);
        for (var i = 0; i < examples.Length; i++)
        {
            var ex = examples[i];
            writer.WriteStartElement("command", "example", CommandNs);
            var title = string.IsNullOrWhiteSpace(ex.Title) ? $"EXAMPLE {i + 1}" : ex.Title.Trim();
            writer.WriteElementString("maml", "title", MamlNs, title);
            if (!string.IsNullOrWhiteSpace(ex.Introduction))
            {
                writer.WriteStartElement("maml", "introduction", MamlNs);
                WriteIntroductionParas(writer, ex.Introduction);
                writer.WriteEndElement(); // maml:introduction
            }
            writer.WriteElementString("dev", "code", DevNs, ex.Code?.TrimEnd() ?? string.Empty);
            writer.WriteStartElement("dev", "remarks", DevNs);
            WriteParas(writer, ex.Remarks ?? string.Empty);
            writer.WriteEndElement(); // dev:remarks
            writer.WriteEndElement(); // example
        }
        writer.WriteEndElement(); // examples
    }

    private static void WriteRelatedLinks(XmlWriter writer, DocumentationCommandHelp cmd)
    {
        var links = (cmd.RelatedLinks ?? Enumerable.Empty<DocumentationLinkHelp>())
            .Where(l => l is not null && (!string.IsNullOrWhiteSpace(l.Text) || !string.IsNullOrWhiteSpace(l.Uri)))
            .ToArray();

        writer.WriteStartElement("command", "relatedLinks", CommandNs);
        foreach (var link in links)
        {
            writer.WriteStartElement("maml", "navigationLink", MamlNs);
            writer.WriteElementString("maml", "linkText", MamlNs, link.Text?.Trim() ?? string.Empty);
            writer.WriteElementString("maml", "uri", MamlNs, link.Uri?.Trim() ?? string.Empty);
            writer.WriteEndElement(); // navigationLink
        }
        writer.WriteEndElement(); // relatedLinks
    }

    private static void WriteNotes(XmlWriter writer, DocumentationCommandHelp cmd)
    {
        var notes = (cmd.Notes ?? Enumerable.Empty<DocumentationNoteHelp>())
            .Where(note => note is not null && (!string.IsNullOrWhiteSpace(note.Title) || !string.IsNullOrWhiteSpace(note.Text)))
            .ToArray();

        writer.WriteStartElement("maml", "alertSet", MamlNs);
        if (notes.Length == 0)
        {
            writer.WriteStartElement("maml", "alert", MamlNs);
            writer.WriteStartElement("maml", "para", MamlNs);
            writer.WriteString(string.Empty);
            writer.WriteEndElement(); // para
            writer.WriteEndElement(); // alert
            writer.WriteEndElement(); // alertSet
            return;
        }

        foreach (var note in notes)
        {
            writer.WriteStartElement("maml", "alert", MamlNs);
            WriteNoteAlert(writer, note);
            writer.WriteEndElement(); // alert
        }

        writer.WriteEndElement(); // alertSet
    }

    private static void WriteParameter(XmlWriter writer, DocumentationParameterHelp p, bool includeParameterValue, string? setName = null, string? syntaxText = null)
    {
        var aliases = (p.Aliases ?? Enumerable.Empty<string>())
            .Where(a => !string.IsNullOrEmpty(a))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var aliasValue = aliases.Length == 0 ? "none" : string.Join(",", aliases);
        var required = ParameterRequiredInSet(p, setName, syntaxText);
        var position = NormalizePosition(ParameterValueInSet(p.ParameterSetPositions, setName, p.Position));
        var pipelineInput = ParameterPipelineInputInSet(p, setName, required);

        var typeName = string.IsNullOrWhiteSpace(p.Type) ? "Object" : p.Type.Trim();
        var isArray = typeName.EndsWith("[]", StringComparison.Ordinal);

        writer.WriteStartElement("command", "parameter", CommandNs);
        writer.WriteAttributeString("required", required ? "true" : "false");
        writer.WriteAttributeString("variableLength", isArray ? "true" : "false");
        writer.WriteAttributeString("globbing", p.AcceptWildcardCharacters ? "true" : "false");
        writer.WriteAttributeString("pipelineInput", string.IsNullOrWhiteSpace(pipelineInput) ? "False" : pipelineInput!.Trim());
        writer.WriteAttributeString("position", position);
        writer.WriteAttributeString("aliases", aliasValue);

        writer.WriteElementString("maml", "name", MamlNs, p.Name.Trim());
        writer.WriteStartElement("maml", "description", MamlNs);
        WriteParas(writer, ParameterDescriptionFallback.Resolve(p.Description, p.Name, p.Type));
        writer.WriteEndElement(); // maml:description

        if (includeParameterValue)
        {
            writer.WriteStartElement("command", "parameterValue", CommandNs);
            writer.WriteAttributeString("required", required ? "true" : "false");
            writer.WriteAttributeString("variableLength", "false");
            writer.WriteString(typeName);
            writer.WriteEndElement(); // parameterValue
        }

        var possibleValues = (p.PossibleValues ?? Enumerable.Empty<string>())
            .Where(value => value is not null)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (possibleValues.Length > 0)
        {
            writer.WriteStartElement("command", "parameterValueGroup", CommandNs);
            foreach (var value in possibleValues)
            {
                writer.WriteStartElement("command", "parameterValue", CommandNs);
                writer.WriteAttributeString("required", "false");
                writer.WriteAttributeString("variableLength", "false");
                writer.WriteString(value);
                writer.WriteEndElement(); // parameterValue
            }
            writer.WriteEndElement(); // parameterValueGroup
        }

        writer.WriteStartElement("dev", "type", DevNs);
        writer.WriteElementString("maml", "name", MamlNs, typeName);
        writer.WriteStartElement("maml", "uri", MamlNs);
        writer.WriteEndElement(); // uri
        writer.WriteEndElement(); // dev:type

        var defaultValue = string.IsNullOrWhiteSpace(p.DefaultValue) ? "None" : p.DefaultValue.Trim();
        writer.WriteElementString("dev", "defaultValue", DevNs, defaultValue);

        writer.WriteEndElement(); // command:parameter
    }

    private static void WriteTypeWithDescription(
        XmlWriter writer,
        DocumentationTypeHelp type,
        bool preserveBoundaryLineBreaks)
    {
        var name = string.IsNullOrWhiteSpace(type.Name)
            ? "None"
            : preserveBoundaryLineBreaks ? type.Name : type.Name.Trim('\r', '\n');
        writer.WriteStartElement("dev", "type", DevNs);
        writer.WriteElementString("maml", "name", MamlNs, name);
        writer.WriteEndElement(); // dev:type

        if (!string.IsNullOrWhiteSpace(type.Description))
        {
            writer.WriteStartElement("maml", "description", MamlNs);
            WriteParas(writer, type.Description);
            writer.WriteEndElement(); // description
        }
    }

    private static void WriteParas(XmlWriter writer, string? text)
    {
        var paras = SplitParas(text);
        foreach (var para in paras)
        {
            writer.WriteElementString("maml", "para", MamlNs, para);
        }

        if (paras.Length == 0)
        {
            writer.WriteStartElement("maml", "para", MamlNs);
            writer.WriteString(string.Empty);
            writer.WriteEndElement();
        }
    }

    private static void WriteIntroductionParas(XmlWriter writer, string? text)
    {
        if (text is null)
        {
            writer.WriteStartElement("maml", "para", MamlNs);
            writer.WriteString(string.Empty);
            writer.WriteEndElement();
            return;
        }

        var normalized = text.Replace("\r\n", "\n").Replace("\r", "\n");
        var paras = normalized
            .Split(new[] { "\n\n" }, StringSplitOptions.None)
            .Select(para => para.Replace("\n", Environment.NewLine))
            .ToArray();

        if (paras.Length == 0)
        {
            writer.WriteStartElement("maml", "para", MamlNs);
            writer.WriteString(string.Empty);
            writer.WriteEndElement();
            return;
        }

        foreach (var para in paras)
        {
            writer.WriteStartElement("maml", "para", MamlNs);
            writer.WriteString(para);
            writer.WriteEndElement();
        }
    }

    private static void WriteNoteAlert(XmlWriter writer, DocumentationNoteHelp note)
    {
        var title = note.Title?.Trim();
        if (!string.IsNullOrWhiteSpace(title))
            writer.WriteElementString("maml", "para", MamlNs, title);

        var textParas = SplitParas(note.Text);
        foreach (var para in textParas)
            writer.WriteElementString("maml", "para", MamlNs, para);

        if (string.IsNullOrWhiteSpace(title) && textParas.Length == 0)
        {
            writer.WriteStartElement("maml", "para", MamlNs);
            writer.WriteString(string.Empty);
            writer.WriteEndElement();
        }
    }

    private static string[] SplitParas(string? text)
    {
        if (text is null) return Array.Empty<string>();
        if (string.IsNullOrWhiteSpace(text)) return Array.Empty<string>();
        var normalized = text.Replace("\r\n", "\n").Replace("\r", "\n").Trim();
        return normalized
            .Split(new[] { "\n\n" }, StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Replace("\n", Environment.NewLine).Trim())     
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToArray();
    }

    private static bool ParameterInSet(DocumentationParameterHelp p, string setName)
    {
        if (p is null) return false;
        var sets = p.ParameterSets ?? Enumerable.Empty<string>();
        foreach (var s in sets)
        {
            if (string.IsNullOrEmpty(s)) continue;
            var sn = s;
            if (sn.Equals("(All)", StringComparison.OrdinalIgnoreCase)) return true;
            if (sn.Equals("__AllParameterSets", StringComparison.OrdinalIgnoreCase)) return true;
            if (sn.Equals(setName, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static string? ParameterValueInSet(
        IReadOnlyDictionary<string, string>? valuesBySet,
        string? setName,
        string? aggregateValue)
    {
        if (!string.IsNullOrEmpty(setName) && valuesBySet is { Count: > 0 })
        {
            foreach (var entry in valuesBySet)
                if (string.Equals(entry.Key, setName, StringComparison.OrdinalIgnoreCase))
                    return entry.Value;
            foreach (var entry in valuesBySet)
                if (string.Equals(entry.Key, "__AllParameterSets", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(entry.Key, "(All)", StringComparison.OrdinalIgnoreCase))
                    return entry.Value;
        }
        return aggregateValue;
    }

    /// <summary>
    /// Combines a set's own pipeline binding with the binding declared for all sets, because PowerShell applies both.
    /// A set that makes the parameter mandatory without its own pipeline binding must receive it as an argument.
    /// </summary>
    private static string? ParameterPipelineInputInSet(DocumentationParameterHelp parameter, string? setName, bool required)
    {
        var inSet = ParameterValueInSet(parameter.ParameterSetPipelineInput, setName, parameter.PipelineInput);
        if (string.IsNullOrEmpty(setName) || parameter.ParameterSetPipelineInput is not { Count: > 0 } valuesBySet)
            return inSet;

        // A module can define a real set named "(All)", so only PowerShell's own name for all sets is shared here.
        var inAllSets = valuesBySet.FirstOrDefault(static entry =>
            string.Equals(entry.Key, "__AllParameterSets", StringComparison.OrdinalIgnoreCase)).Value;
        var acceptsInSet = Accepts(inSet, "ByValue") || Accepts(inSet, "ByPropertyName");
        if (required && !acceptsInSet) return inSet;

        var byValue = Accepts(inSet, "ByValue") || Accepts(inAllSets, "ByValue");
        var byPropertyName = Accepts(inSet, "ByPropertyName") || Accepts(inAllSets, "ByPropertyName");
        if (byValue && byPropertyName) return "True (ByValue, ByPropertyName)";
        if (byValue) return "True (ByValue)";
        return byPropertyName ? "True (ByPropertyName)" : inSet;

        static bool Accepts(string? pipelineInput, string binding)
            => pipelineInput is not null && pipelineInput.IndexOf(binding, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static bool ParameterRequiredInSet(DocumentationParameterHelp p, string? setName, string? syntaxText)
    {
        if (p is null) return false;
        if (string.IsNullOrEmpty(setName)) return DocumentationParameterRequiredResolver.IsAlwaysRequired(p);

        var setRequired = p.ParameterSetRequired;
        if (setRequired is null || setRequired.Count == 0)
            return TryResolveRequiredFromSyntax(syntaxText, p.Name) ?? p.Required;

        var normalizedSetName = setName!;
        foreach (var entry in setRequired)
        {
            if (string.IsNullOrEmpty(entry.Key)) continue;
            if (entry.Key.Equals(normalizedSetName, StringComparison.OrdinalIgnoreCase))
                return entry.Value;
        }

        foreach (var entry in setRequired)
        {
            if (string.IsNullOrEmpty(entry.Key)) continue;
            var key = entry.Key;
            if (key.Equals("(All)", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("__AllParameterSets", StringComparison.OrdinalIgnoreCase))
                return entry.Value;
        }

        return TryResolveRequiredFromSyntax(syntaxText, p.Name) ?? p.Required;
    }

    private static bool? TryResolveRequiredFromSyntax(string? syntaxText, string? parameterName)
    {
        if (string.IsNullOrWhiteSpace(syntaxText) || string.IsNullOrWhiteSpace(parameterName))
            return null;

        var name = parameterName!.Trim();
        var text = syntaxText!;
        var depth = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == '[')
            {
                depth++;
                continue;
            }

            if (ch == ']')
            {
                if (depth > 0) depth--;
                continue;
            }

            if (ch != '-') continue;
            if (i > 0 && IsParameterNameCharacter(text[i - 1])) continue;
            if (i + 1 + name.Length > text.Length) continue;
            if (!text.AsSpan(i + 1, name.Length).Equals(name.AsSpan(), StringComparison.OrdinalIgnoreCase)) continue;

            var after = i + 1 + name.Length;
            if (after < text.Length && IsParameterNameCharacter(text[after])) continue;
            return depth == 0;
        }

        return null;
    }

    private static bool IsParameterNameCharacter(char ch)
    {
        return char.IsLetterOrDigit(ch) || ch == '_' || ch == '-';
    }

    private static string NormalizePosition(string? position)
    {
        if (position is null) return "named";
        if (string.IsNullOrWhiteSpace(position)) return "named";
        var p = position.Trim();
        if (p.Equals("Named", StringComparison.OrdinalIgnoreCase)) return "named";
        return p;
    }

    private static (string Verb, string Noun) SplitVerbNoun(string commandName)
    {
        if (string.IsNullOrWhiteSpace(commandName)) return (string.Empty, string.Empty);
        var idx = commandName.IndexOf('-');
        if (idx <= 0 || idx >= commandName.Length - 1) return (string.Empty, string.Empty);
        return (commandName.Substring(0, idx), commandName.Substring(idx + 1));
    }

    private static string Coalesce(string? primary, string? secondary)
    {
        if (primary is not null && !string.IsNullOrWhiteSpace(primary)) return primary.Trim();
        return secondary?.Trim() ?? string.Empty;
    }

    private static void NormalizeGeneratedTextFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return;

        var text = File.ReadAllText(path, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        var normalized = GeneratedTextNormalizer.Normalize(text);
        if (string.Equals(text, normalized, StringComparison.Ordinal))
            return;

        File.WriteAllText(path, normalized, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }
}
