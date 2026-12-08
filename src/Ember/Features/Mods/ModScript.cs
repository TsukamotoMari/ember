using System.Text.Json;

namespace Ember.Features.Mods;

/// <summary>
/// Builds the document-created script that applies the enabled mods. Styles go in constructed style sheets,
/// which a page's Content Security Policy doesn't block, and are re-added if a single-page app drops them.
/// The script exposes nothing to the page and talks to nothing.
/// </summary>
internal static class ModScript
{
    private sealed record Rule(string re, string css, bool top, bool light);

    /// <summary>Null when no mod is enabled.</summary>
    public static string? Build(IEnumerable<string> enabledPresets, IEnumerable<UserMod> userMods)
    {
        var enabled = enabledPresets.ToHashSet(StringComparer.Ordinal);
        var rules = ModCatalog.Presets.Where(p => enabled.Contains(p.Id))
            .Select(p => new Rule(HostPattern.ToRegex(p.Sites), p.Css, p.TopFrameOnly, p.LightPagesOnly))
            .Concat(userMods.Where(m => m.Enabled && !string.IsNullOrWhiteSpace(m.Css))
                .Select(m => new Rule(HostPattern.ToRegex(m.Sites), m.Css, false, false)))
            .ToList();
        return rules.Count == 0 ? null : Template.Replace("/*RULES*/", JsonSerializer.Serialize(rules));
    }

    private const string Template = """
        (() => {
          const host = location.hostname;
          if (host === 'ember.newtab') return;
          const rules = /*RULES*/.filter(r => (!r.top || window === window.top) && new RegExp(r.re, 'i').test(host));
          if (!rules.length) return;

          const sheets = rules.map(r => {
            const sheet = new CSSStyleSheet();
            sheet.replaceSync(r.css);
            return { sheet, light: r.light, on: true };
          });
          const keep = () => {
            const missing = sheets.filter(s => s.on && !document.adoptedStyleSheets.includes(s.sheet)).map(s => s.sheet);
            if (missing.length) document.adoptedStyleSheets = [...document.adoptedStyleSheets, ...missing];
          };
          const isDark = () => {
            for (const element of [document.body, document.documentElement]) {
              if (!element) continue;
              const [r, g, b, a = 1] = (getComputedStyle(element).backgroundColor.match(/[\d.]+/g) || []).map(Number);
              if (a > 0.5) return 0.299 * r + 0.587 * g + 0.114 * b < 100;
            }
            return false;
          };
          // Judge the page's own colours: take the sheet off, look, and put it back before anything is painted.
          const judge = () => {
            for (const s of sheets.filter(s => s.light)) {
              document.adoptedStyleSheets = document.adoptedStyleSheets.filter(x => x !== s.sheet);
              s.on = !isDark();
            }
            keep();
          };

          keep();
          setInterval(keep, 1000);
          addEventListener('popstate', keep);
          if (sheets.some(s => s.light)) {
            addEventListener('DOMContentLoaded', judge);
            addEventListener('load', judge);
          }
        })();
        """;
}
