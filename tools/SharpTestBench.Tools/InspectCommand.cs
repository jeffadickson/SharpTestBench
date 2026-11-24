using System.Text;
using System.Text.Json;

namespace SharpTestBench.Tools;

internal static class InspectCommand
{
    public static void Execute(ToolContext context, string[] arguments)
    {
        var options = new Options(arguments);
        options.Only("--output", "--results", "--events", "--coverage", "--vcd", "--compare-vcd", "--title");

        string output = Path.GetFullPath(options.Require("--output"), context.Root);
        string title = options.Get("--title", "SharpTestBench Verification Explorer")!;
        string? resultsPath = options.Get("--results");
        string? eventsPath = options.Get("--events");
        string? coveragePath = options.Get("--coverage");
        string? vcdPath = options.Get("--vcd");
        string? compareVcdPath = options.Get("--compare-vcd");

        string html = BuildHtml(
            title,
            resultsPath is null ? null : Path.GetFullPath(resultsPath, context.Root),
            eventsPath is null ? null : Path.GetFullPath(eventsPath, context.Root),
            coveragePath is null ? null : Path.GetFullPath(coveragePath, context.Root),
            vcdPath is null ? null : Path.GetFullPath(vcdPath, context.Root),
            compareVcdPath is null ? null : Path.GetFullPath(compareVcdPath, context.Root));

        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        File.WriteAllText(output, html, new UTF8Encoding(false));
        Console.WriteLine("INSPECT_HTML " + output);
    }

    internal static string BuildHtml(string title, string? resultsPath, string? eventsPath, string? coveragePath, string? vcdPath, string? compareVcdPath)
    {
        object? results = null;
        if (resultsPath is not null && File.Exists(resultsPath))
        {
            using var doc = StrictJson.Read(resultsPath);
            results = doc.RootElement.Clone();
        }

        var events = new List<JsonElement>();
        if (eventsPath is not null && File.Exists(eventsPath))
        {
            foreach (var line in File.ReadLines(eventsPath))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                using var doc = StrictJson.Parse(line);
                events.Add(doc.RootElement.Clone());
            }
        }

        object? coverage = null;
        if (coveragePath is not null && File.Exists(coveragePath))
        {
            using var doc = StrictJson.Read(coveragePath);
            coverage = doc.RootElement.Clone();
        }

        VcdWaveform? primaryVcd = vcdPath is not null && File.Exists(vcdPath) ? WaveReader.ParseFile(vcdPath) : null;
        VcdDiffReport? diff = null;
        if (primaryVcd is not null && compareVcdPath is not null && File.Exists(compareVcdPath))
        {
            var otherVcd = WaveReader.ParseFile(compareVcdPath);
            diff = VcdParser.Compare(vcdPath!, primaryVcd, compareVcdPath, otherVcd);
        }

        var payload = new
        {
            title,
            results,
            events,
            coverage,
            waveform = primaryVcd is null ? null : new
            {
                timescale = primaryVcd.Timescale,
                maxTime = primaryVcd.MaxTime,
                signals = primaryVcd.Signals.Select(s => new
                {
                    id = s.Id,
                    name = s.FullName,
                    width = s.Width,
                    kind = s.Kind,
                    changes = primaryVcd.ChangesById.TryGetValue(s.Id, out var c)
                        ? c.Select(x => new { t = x.Time, v = x.Value }).ToArray()
                        : []
                }).ToArray()
            },
            diff
        };

        // Escape </script> safely inside inline JSON script block.
        string json = JsonSerializer.Serialize(payload).Replace("</", "<\\/", StringComparison.Ordinal);
        string safeTitle = System.Net.WebUtility.HtmlEncode(title);

        return $$"""
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width,initial-scale=1" />
<title>{{safeTitle}}</title>
<style>
  :root { --bg:#0d1117; --panel:#161b22; --border:#30363d; --text:#e6edf3; --muted:#8b949e; --accent:#58a6ff; --ok:#3fb950; --warn:#d29922; --err:#f85149; }
  * { box-sizing:border-box; }
  body { margin:0; font:13px/1.45 ui-monospace,SFMono-Regular,Menlo,Consolas,monospace; background:var(--bg); color:var(--text); }
  header { padding:12px 18px; border-bottom:1px solid var(--border); display:flex; align-items:center; justify-content:space-between; background:var(--panel); }
  header h1 { margin:0; font-size:15px; font-weight:600; }
  .pill { padding:2px 8px; border-radius:999px; font-size:11px; border:1px solid var(--border); margin-left:6px; }
  .pill.ok { color:var(--ok); border-color:var(--ok); }
  .pill.err { color:var(--err); border-color:var(--err); }
  .pill.warn { color:var(--warn); border-color:var(--warn); }
  main { display:grid; grid-template-columns:1fr; gap:12px; padding:12px 16px; }
  section { background:var(--panel); border:1px solid var(--border); border-radius:8px; overflow:hidden; }
  section h2 { margin:0; padding:8px 12px; font-size:12px; text-transform:uppercase; letter-spacing:.06em; color:var(--muted); border-bottom:1px solid var(--border); display:flex; justify-content:space-between; align-items:center; }
  .toolbar { display:flex; gap:8px; align-items:center; padding:8px 12px; border-bottom:1px solid var(--border); flex-wrap:wrap; }
  input, select, button { background:var(--bg); color:var(--text); border:1px solid var(--border); border-radius:4px; padding:4px 8px; font:inherit; }
  button { cursor:pointer; } button:hover { border-color:var(--accent); }
  #waveCanvas { width:100%; height:280px; display:block; cursor:crosshair; }
  table { width:100%; border-collapse:collapse; font-size:12px; }
  th, td { text-align:left; padding:5px 10px; border-bottom:1px solid var(--border); vertical-align:top; }
  tr.clickable { cursor:pointer; } tr.clickable:hover { background:#1f2937; }
  .scroll { max-height:240px; overflow:auto; }
  .bar { height:8px; background:#21262d; border-radius:4px; overflow:hidden; min-width:120px; }
  .bar > div { height:100%; background:var(--ok); }
  .grid2 { display:grid; grid-template-columns:1fr 1fr; gap:12px; }
  @media (max-width:960px) { .grid2 { grid-template-columns:1fr; } }
</style>
</head>
<body>
<header>
  <h1>{{safeTitle}}</h1>
  <div id="summaryPills"></div>
</header>
<main>
  <section id="waveSection">
    <h2><span>Interactive Digital Waveform</span><span id="cursorReadout">t = 0</span></h2>
    <div class="toolbar">
      <input id="sigFilter" placeholder="Filter signals..." />
      <select id="radix"><option value="hex">Hex</option><option value="bin">Bin</option><option value="dec">Dec</option></select>
      <button id="zoomIn">Zoom +</button>
      <button id="zoomOut">Zoom -</button>
      <button id="zoomFit">Fit</button>
    </div>
    <canvas id="waveCanvas"></canvas>
  </section>

  <section id="diffSection" style="display:none">
    <h2><span>Differential Waveform &amp; X-Optimism Report</span><span id="diffSummary"></span></h2>
    <div class="scroll"><table id="diffTable"><thead><tr><th>Time</th><th>Signal</th><th>Kind</th><th>Left</th><th>Right</th></tr></thead><tbody></tbody></table></div>
  </section>

  <div class="grid2">
    <section>
      <h2><span>Structured Simulation Log (click to jump)</span><span id="logCount"></span></h2>
      <div class="scroll"><table id="logTable"><thead><tr><th>TimeStep</th><th>Level</th><th>Task</th><th>Source</th><th>Message</th></tr></thead><tbody></tbody></table></div>
    </section>
    <section>
      <h2><span>Functional Coverage &amp; Test Results</span><span id="covSummary"></span></h2>
      <div class="scroll" id="covContainer"></div>
    </section>
  </div>
</main>
<script id="stb-data" type="application/json">{{json}}</script>
<script>
const DATA = JSON.parse(document.getElementById('stb-data').textContent);
let cursorTime = 0, viewStart = 0, viewEnd = (DATA.waveform && DATA.waveform.maxTime) ? Math.max(10, DATA.waveform.maxTime) : 100;

function formatVal(raw, width, radix) {
  if (!raw) return 'x';
  if (/[xz]/i.test(raw)) return raw;
  if (radix === 'bin' || width === 1) return raw;
  try {
    const n = BigInt('0b' + raw);
    return radix === 'hex' ? '0x' + n.toString(16).toUpperCase() : n.toString(10);
  } catch { return raw; }
}

function jumpTo(t) {
  cursorTime = Number(t) || 0;
  const span = Math.max(10, viewEnd - viewStart);
  if (cursorTime < viewStart || cursorTime > viewEnd) {
    viewStart = Math.max(0, cursorTime - span * 0.25);
    viewEnd = viewStart + span;
  }
  renderWave();
}

function renderPills() {
  const host = document.getElementById('summaryPills');
  const pills = [];
  if (Array.isArray(DATA.results)) {
    const passed = DATA.results.filter(r => r.Status === 'passed').length;
    const failed = DATA.results.filter(r => r.Status === 'failed').length;
    pills.push(`<span class="pill ${failed ? 'err' : 'ok'}">${passed}/${DATA.results.length} tests passed</span>`);
  }
  if (DATA.waveform) pills.push(`<span class="pill">${DATA.waveform.signals.length} signals (${DATA.waveform.timescale})</span>`);
  if (DATA.diff) {
    pills.push(`<span class="pill ${DATA.diff.Divergent ? 'err' : 'ok'}">Diff: ${DATA.diff.TotalMismatches} mismatches (${DATA.diff.XOptimismCount} X-opt)</span>`);
  }
  host.innerHTML = pills.join('');
}

function renderWave() {
  const canvas = document.getElementById('waveCanvas');
  const ctx = canvas.getContext('2d');
  const dpr = window.devicePixelRatio || 1;
  const w = canvas.clientWidth || 900, h = canvas.clientHeight || 280;
  canvas.width = w * dpr; canvas.height = h * dpr;
  ctx.scale(dpr, dpr);
  ctx.fillStyle = '#0d1117'; ctx.fillRect(0, 0, w, h);

  if (!DATA.waveform || !DATA.waveform.signals.length) {
    ctx.fillStyle = '#8b949e'; ctx.fillText('No VCD waveform attached.', 16, 32);
    return;
  }

  const filter = document.getElementById('sigFilter').value.trim().toLowerCase();
  const radix = document.getElementById('radix').value;
  const sigs = DATA.waveform.signals.filter(s => !filter || s.name.toLowerCase().includes(filter));
  const labelW = 200, rowH = 26, topH = 22;
  const plotW = Math.max(100, w - labelW - 12);
  const span = Math.max(1, viewEnd - viewStart);
  const toX = t => labelW + ((t - viewStart) / span) * plotW;

  ctx.strokeStyle = '#30363d'; ctx.beginPath(); ctx.moveTo(labelW, 0); ctx.lineTo(labelW, h); ctx.stroke();
  ctx.fillStyle = '#8b949e'; ctx.font = '11px monospace';
  for (let i = 0; i <= 5; i++) {
    const t = Math.round(viewStart + (span * i) / 5);
    const x = toX(t);
    ctx.fillText('#' + t, x + 2, 14);
    ctx.strokeStyle = '#1f242c'; ctx.beginPath(); ctx.moveTo(x, topH); ctx.lineTo(x, h); ctx.stroke();
  }

  sigs.slice(0, Math.floor((h - topH) / rowH)).forEach((sig, idx) => {
    const y = topH + idx * rowH;
    ctx.fillStyle = '#e6edf3'; ctx.fillText(sig.name.slice(-26), 8, y + 16);
    ctx.strokeStyle = '#1b2028'; ctx.beginPath(); ctx.moveTo(0, y + rowH); ctx.lineTo(w, y + rowH); ctx.stroke();

    const ch = sig.changes;
    for (let i = 0; i < ch.length; i++) {
      const t0 = ch[i].t;
      const t1 = (i + 1 < ch.length) ? ch[i + 1].t : Math.max(viewEnd, DATA.waveform.maxTime);
      if (t1 < viewStart || t0 > viewEnd) continue;
      const x0 = Math.max(labelW, toX(t0)), x1 = Math.min(w - 12, toX(t1));
      const v = ch[i].v;
      const hasX = /x/i.test(v), hasZ = /z/i.test(v);
      const color = hasX ? '#f85149' : hasZ ? '#d29922' : '#3fb950';
      ctx.strokeStyle = color; ctx.lineWidth = 1.5;
      if (sig.width === 1) {
        const ly = v === '1' ? y + 5 : v === '0' ? y + rowH - 5 : y + rowH / 2;
        ctx.beginPath(); ctx.moveTo(x0, ly); ctx.lineTo(x1, ly); ctx.stroke();
      } else {
        ctx.strokeRect(x0, y + 4, Math.max(2, x1 - x0), rowH - 8);
        if (x1 - x0 > 30) {
          ctx.fillStyle = color;
          ctx.fillText(formatVal(v, sig.width, radix), x0 + 4, y + 16);
        }
      }
    }
  });

  const cx = toX(cursorTime);
  if (cx >= labelW && cx <= w - 12) {
    ctx.strokeStyle = '#58a6ff'; ctx.lineWidth = 1.5;
    ctx.beginPath(); ctx.moveTo(cx, 0); ctx.lineTo(cx, h); ctx.stroke();
  }
  document.getElementById('cursorReadout').textContent = `t = ${Math.round(cursorTime)} (${DATA.waveform.timescale})`;
}

function renderTables() {
  const logBody = document.querySelector('#logTable tbody');
  const events = DATA.events || [];
  document.getElementById('logCount').textContent = `${events.length} events`;
  logBody.innerHTML = events.map(e => {
    const t = e.TimeStep ?? 0;
    const src = e.SourceFile ? `${e.SourceFile.split(/[\\/]/).pop()}:${e.SourceLine || 0}` : '-';
    return `<tr class="clickable" onclick="jumpTo(${Number(t)})"><td>${t}</td><td>${e.Level || e.Kind || ''}</td><td>${e.TaskName || '-'}</td><td>${src}</td><td>${(e.Message || '').replace(/</g,'&lt;')}</td></tr>`;
  }).join('');

  if (DATA.diff) {
    document.getElementById('diffSection').style.display = '';
    document.getElementById('diffSummary').textContent = `${DATA.diff.TotalMismatches} mismatches (${DATA.diff.XOptimismCount} X-optimism)`;
    document.querySelector('#diffTable tbody').innerHTML = (DATA.diff.Samples || []).map(d =>
      `<tr class="clickable" onclick="jumpTo(${Number(d.Time)})"><td>${d.Time}</td><td>${d.Signal}</td><td>${d.IsXOptimism ? 'X-optimism' : 'value'}</td><td>${d.LeftValue}</td><td>${d.RightValue}</td></tr>`
    ).join('');
  }

  const cov = document.getElementById('covContainer');
  const parts = [];
  if (DATA.coverage && Array.isArray(DATA.coverage.Tests)) {
    for (const test of DATA.coverage.Tests) {
      const pct = test.Coverage?.Percent ?? 0;
      parts.push(`<div style="padding:8px 12px;border-bottom:1px solid var(--border)"><strong>${test.Test}</strong> — ${pct.toFixed(1)}%</div>`);
      for (const pt of (test.Coverage?.Points || [])) {
        parts.push(`<div style="padding:6px 12px;display:flex;justify-content:space-between;align-items:center"><span>${pt.Name} (${pt.Samples} samples)</span><div class="bar"><div style="width:${Math.min(100, pt.Percent || 0)}%"></div></div></div>`);
      }
    }
  } else if (Array.isArray(DATA.results)) {
    parts.push('<table><thead><tr><th>Test</th><th>Status</th><th>Seed</th><th>Seconds</th></tr></thead><tbody>' +
      DATA.results.map(r => `<tr><td>${r.Name}</td><td>${r.Status}</td><td>${r.Seed ?? ''}</td><td>${(r.Seconds ?? 0).toFixed(3)}</td></tr>`).join('') + '</tbody></table>');
  } else {
    parts.push('<div style="padding:12px;color:var(--muted)">No coverage or results JSON attached.</div>');
  }
  cov.innerHTML = parts.join('');
}

document.getElementById('waveCanvas').addEventListener('click', e => {
  const rect = e.target.getBoundingClientRect();
  const x = e.clientX - rect.left;
  if (x > 200) jumpTo(viewStart + ((x - 200) / Math.max(100, rect.width - 212)) * (viewEnd - viewStart));
});
document.getElementById('zoomIn').onclick = () => { const c = (viewStart + viewEnd) / 2, s = Math.max(4, (viewEnd - viewStart) * 0.5); viewStart = Math.max(0, c - s / 2); viewEnd = viewStart + s; renderWave(); };
document.getElementById('zoomOut').onclick = () => { const c = (viewStart + viewEnd) / 2, s = (viewEnd - viewStart) * 2; viewStart = Math.max(0, c - s / 2); viewEnd = viewStart + s; renderWave(); };
document.getElementById('zoomFit').onclick = () => { viewStart = 0; viewEnd = (DATA.waveform && DATA.waveform.maxTime) ? Math.max(10, DATA.waveform.maxTime) : 100; renderWave(); };
document.getElementById('sigFilter').oninput = renderWave;
document.getElementById('radix').onchange = renderWave;

renderPills(); renderTables(); renderWave();
</script>
</body>
</html>
""";
    }
}
