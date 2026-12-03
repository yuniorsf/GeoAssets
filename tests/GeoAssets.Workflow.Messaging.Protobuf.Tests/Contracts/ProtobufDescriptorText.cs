using System.Globalization;
using System.Text;
using Google.Protobuf;
using Google.Protobuf.Reflection;

namespace GeoAssets.Workflow.Messaging.Protobuf.Tests.Contracts;

/// <summary>
/// XD01-528: a <c>.proto</c> file's compiled descriptor as stable, reviewable text — every element of its
/// <see cref="FileDescriptorProto"/> that changes what goes on the wire or what a consumer's generated code reads: package,
/// imports, file options, every message (nested map entries included) with each field's number, name, type, type name, label,
/// <c>proto3_optional</c> flag, oneof, JSON name, default and options, its oneofs, extension and reserved ranges and reserved
/// names; every enum with its values, options, reserved ranges and names; services and extensions. Comments and source
/// positions are not part of a compiled descriptor, so editing them never changes this text.
/// </summary>
internal static class ProtobufDescriptorText
{
    public static string Render(FileDescriptor file)
    {
        ArgumentNullException.ThrowIfNull(file);

        var proto = FileDescriptorProto.Parser.ParseFrom(file.SerializedData);
        var text = new StringBuilder();

        Line(text, 0, $"file {proto.Name}");
        Line(text, 0, $"syntax {proto.Syntax}");
        if (proto.HasEdition) Line(text, 0, $"edition {proto.Edition}");
        Line(text, 0, $"package {proto.Package}");
        foreach (var dependency in proto.Dependency) Line(text, 0, $"import {dependency}");
        foreach (var index in proto.PublicDependency) Line(text, 0, $"public import #{index}");
        foreach (var index in proto.WeakDependency) Line(text, 0, $"weak import #{index}");
        Options(text, 0, proto.Options);

        foreach (var enumType in proto.EnumType) Enum(text, 0, enumType);
        foreach (var message in proto.MessageType) Message(text, 0, message);
        foreach (var extension in proto.Extension) Field(text, 0, "extension", extension, oneofs: null);
        foreach (var service in proto.Service)
        {
            Line(text, 0, $"service {service.Name}");
            Options(text, 1, service.Options);
            foreach (var method in service.Method)
            {
                Line(text, 1, $"rpc {method.Name}({Stream(method.ClientStreaming)}{method.InputType}) returns ({Stream(method.ServerStreaming)}{method.OutputType})");
                Options(text, 2, method.Options);
            }
        }

        return text.ToString();
    }

    private static void Message(StringBuilder text, int depth, DescriptorProto message)
    {
        Line(text, depth, string.Empty);
        Line(text, depth, $"message {message.Name}");
        Options(text, depth + 1, message.Options);
        foreach (var field in message.Field) Field(text, depth + 1, "field", field, message.OneofDecl);
        foreach (var oneof in message.OneofDecl)
        {
            var synthetic = message.Field.Any(f => f.HasOneofIndex && message.OneofDecl[f.OneofIndex] == oneof && f.Proto3Optional);
            Line(text, depth + 1, $"oneof {oneof.Name}{(synthetic ? " (synthetic: proto3 optional)" : string.Empty)}");
            Options(text, depth + 2, oneof.Options);
        }

        foreach (var range in message.ExtensionRange) Line(text, depth + 1, $"extensions {range.Start} to {range.End - 1}");
        Line(text, depth + 1, "reserved numbers: " + Ranges(message.ReservedRange.Select(r => (r.Start, r.End))));
        Line(text, depth + 1, "reserved names: " + Names(message.ReservedName));
        foreach (var extension in message.Extension) Field(text, depth + 1, "extension", extension, oneofs: null);
        foreach (var enumType in message.EnumType) Enum(text, depth + 1, enumType);
        foreach (var nested in message.NestedType) Message(text, depth + 1, nested);
    }

    private static void Field(StringBuilder text, int depth, string kind, FieldDescriptorProto field, Google.Protobuf.Collections.RepeatedField<OneofDescriptorProto>? oneofs)
    {
        var line = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"{kind} {field.Number} {field.Name}: {field.Type}");
        if (field.HasTypeName) line.Append(' ').Append(field.TypeName);
        line.Append(' ').Append(field.Label);
        if (field.Proto3Optional) line.Append(" proto3_optional");
        if (field.HasOneofIndex && oneofs is not null) line.Append(" oneof=").Append(oneofs[field.OneofIndex].Name);
        if (field.HasJsonName) line.Append(" json=").Append(field.JsonName);
        if (field.HasDefaultValue) line.Append(" default=").Append(field.DefaultValue);
        if (field.HasExtendee) line.Append(" extends=").Append(field.Extendee);
        Line(text, depth, line.ToString());
        Options(text, depth + 1, field.Options);
    }

    private static void Enum(StringBuilder text, int depth, EnumDescriptorProto enumType)
    {
        Line(text, depth, string.Empty);
        Line(text, depth, $"enum {enumType.Name}");
        Options(text, depth + 1, enumType.Options);
        foreach (var value in enumType.Value)
        {
            Line(text, depth + 1, $"value {value.Number} {value.Name}");
            Options(text, depth + 2, value.Options);
        }

        Line(text, depth + 1, "reserved numbers: " + Ranges(enumType.ReservedRange.Select(r => (r.Start, r.End + 1))));
        Line(text, depth + 1, "reserved names: " + Names(enumType.ReservedName));
    }

    /// <summary>Options as their canonical JSON (empty options print nothing).</summary>
    private static void Options(StringBuilder text, int depth, IMessage? options)
    {
        if (options is null || options.CalculateSize() == 0) return;
        Line(text, depth, "options " + JsonFormatter.Default.Format(options));
    }

    /// <summary>Message reserved ranges are end-exclusive; enum ranges arrive here already made end-exclusive.</summary>
    private static string Ranges(IEnumerable<(int Start, int End)> ranges)
    {
        var rendered = ranges.Select(r => r.End - 1 == r.Start
            ? r.Start.ToString(CultureInfo.InvariantCulture)
            : string.Create(CultureInfo.InvariantCulture, $"{r.Start} to {r.End - 1}")).ToList();
        return rendered.Count == 0 ? "(none)" : string.Join(", ", rendered);
    }

    private static string Names(IEnumerable<string> names)
    {
        var list = names.ToList();
        return list.Count == 0 ? "(none)" : string.Join(", ", list);
    }

    private static string Stream(bool streaming) => streaming ? "stream " : string.Empty;

    private static void Line(StringBuilder text, int depth, string line) =>
        text.Append(' ', line.Length == 0 ? 0 : depth * 2).Append(line).Append('\n');
}
