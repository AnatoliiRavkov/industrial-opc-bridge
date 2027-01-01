using System;
using System.Collections.Generic;
using System.Linq;

namespace ModbusOpcServer;

internal static class TiaDbComparison
{
    internal sealed class Change
    {
        internal readonly TagConfiguration Before;
        internal readonly TagConfiguration After;
        internal Change(TagConfiguration before, TagConfiguration after) { Before = before; After = after; }
        internal bool WritableTypeChange => Before?.Writable == true && After != null &&
            (TagCodec.Resolve(new DeviceConfiguration { Mode = "S7" }, Before) != After.DataType ||
                After.DataType == TagDataType.String && Before.StringLength != After.StringLength);
    }

    internal static Change[] Compare(TagConfiguration[] current, TagConfiguration[] imported, bool complete)
    {
        var block = imported[0].DataBlock;
        var previous = current.Where(tag => tag.S7Area == S7Area.DB && tag.DataBlock == block)
            .ToDictionary(tag => tag.Name, StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var changes = new List<Change>();
        foreach (var tag in imported)
        {
            if (!names.Add(tag.Name))
                throw new FormatException(UiLanguage.T($"Имя {tag.Name} повторяется в экспорте.", $"Duplicate name {tag.Name} in the export."));
            if (!previous.TryGetValue(tag.Name, out var prior))
            {
                changes.Add(new Change(null, tag));
                continue;
            }
            var oldType = prior.DataType == TagDataType.Auto
                ? (prior.S7Bit >= 0 ? TagDataType.Boolean : TagDataType.UInt16) : prior.DataType;
            if (prior.Address == tag.Address && prior.S7Bit == tag.S7Bit && oldType == tag.DataType &&
                (tag.DataType != TagDataType.String || prior.StringLength == tag.StringLength)) continue;
            var updated = prior.Copy();
            updated.Address = tag.Address;
            updated.S7Bit = tag.S7Bit;
            updated.DataType = tag.DataType;
            if (tag.DataType == TagDataType.String) updated.StringLength = tag.StringLength;
            changes.Add(new Change(prior, updated));
        }
        if (complete)
            changes.AddRange(previous.Values.Where(tag => !names.Contains(tag.Name)).Select(tag => new Change(tag, null)));
        return changes.ToArray();
    }

    internal static TagConfiguration[] Apply(TagConfiguration[] current, Change[] chosen)
    {
        var updates = chosen.Where(change => change.Before != null).ToDictionary(change => change.Before);
        var untouched = current.Where(tag => !updates.ContainsKey(tag)).ToArray();
        var added = chosen.Where(change => change.After != null).Select(change => change.After).ToArray();
        var settings = new DeviceConfiguration { Mode = "S7", Tags = untouched };
        foreach (var tag in added)
        {
            TagProcessing.Validate(settings, tag);
            if (tag.DataType == TagDataType.String && (tag.SwapBytes || tag.ReverseWords))
                throw new FormatException(tag.Name + UiLanguage.T(" — отключите перестановку байтов и слов перед переходом на STRING.",
                    " — disable byte and word swapping before changing to STRING."));
        }
        var conflict = S7BatchForm.FindConflicts(settings, added, true).FirstOrDefault(row => row.Conflict != null);
        if (conflict != null)
            throw new FormatException($"{conflict.Tag.Name} · {conflict.Conflict}");
        return current.Select(tag => updates.TryGetValue(tag, out var update) ? update.After : tag)
            .Where(tag => tag != null).Concat(chosen.Where(change => change.Before == null).Select(change => change.After)).ToArray();
    }
}
