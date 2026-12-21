using System;
using System.Collections.Generic;
using System.Linq;

namespace OMNIX.Core.Agent
{
    /// <summary>
    /// Manual skill picker logic (UI combo above the chat input).
    /// "Auto" (null/empty id) keeps the deterministic SkillSelector routing;
    /// an explicit pick pins exactly one host-compatible pack for the next
    /// requests in that pane. A pick can never widen the surface: unknown,
    /// malformed or other-host ids resolve to Auto, and pinning a skill only
    /// loads its know-how slice — the load_skill gate, Ask/Plan/Edit mode and
    /// write confirmation are unchanged. Pure logic, no Office/UI dependency.
    /// </summary>
    public static class SkillPicker
    {
        public sealed class Option
        {
            public string Id;        // null = Auto
            public string Label;     // fa/en title (+ version for real packs)
            public bool IsAuto { get { return Id == null; } }
        }

        /// <summary>Auto first, then host-compatible packs (exact-host before
        /// Any-host, then priority, then title), deduped by id. Bounded so a
        /// huge user skills folder cannot flood the combo.</summary>
        public const int MaxOptions = 32;

        public static List<Option> Options(
            IEnumerable<SkillPack> packs, SkillHost host, bool persian,
            string autoLabel)
        {
            var options = new List<Option>
            {
                new Option { Id = null, Label = string.IsNullOrWhiteSpace(autoLabel)
                    ? (persian ? "خودکار" : "Auto") : autoLabel }
            };
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pack in (packs ?? Enumerable.Empty<SkillPack>())
                         .Where(p => p != null && !string.IsNullOrWhiteSpace(p.Id)
                                     && (p.Host == SkillHost.Any || p.Host == host))
                         .OrderBy(p => p.Host == host ? 0 : 1)
                         .ThenByDescending(p => p.Priority)
                         .ThenBy(p => p.Title(persian), StringComparer.OrdinalIgnoreCase)
                         .ThenBy(p => p.Id, StringComparer.Ordinal))
            {
                if (!seen.Add(pack.Id)) continue;
                options.Add(new Option
                {
                    Id = pack.Id,
                    Label = pack.Title(persian) + " v" + pack.DisplayVersion
                });
                if (options.Count >= MaxOptions) break;
            }
            return options;
        }

        /// <summary>Resolve a picker selection to a pack, or null for
        /// Auto/invalid/other-host (fail back to auto-routing, never throw,
        /// never load a skill the gate would reject in this host).</summary>
        public static SkillPack Resolve(
            IEnumerable<SkillPack> packs, SkillHost host, string selectedId)
        {
            if (string.IsNullOrWhiteSpace(selectedId)) return null;
            string id = selectedId.Trim();
            if (string.Equals(id, "auto", StringComparison.OrdinalIgnoreCase))
                return null;
            return (packs ?? Enumerable.Empty<SkillPack>()).FirstOrDefault(p =>
                p != null && string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)
                && (p.Host == SkillHost.Any || p.Host == host));
        }

        /// <summary>Effective skill list for a request: the pinned pack alone
        /// when the user picked one, otherwise the auto-selected list.</summary>
        public static List<SkillPack> Effective(
            IEnumerable<SkillPack> packs, SkillHost host, string selectedId,
            string requestText, string taskType = null)
        {
            var packList = (packs ?? Enumerable.Empty<SkillPack>())
                .Where(p => p != null).ToList();
            var pinned = Resolve(packList, host, selectedId);
            if (pinned != null) return new List<SkillPack> { pinned };
            return SkillSelector.Select(packList, host, requestText, taskType);
        }
    }
}
