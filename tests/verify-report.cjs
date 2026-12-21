// Optional offline UI regression. Synthetic runs only, isolated from measurement archives.
const { chromium } = require("playwright");
const assert = require("node:assert/strict");
const fs = require("node:fs/promises");

async function verify() {
  const template = await fs.readFile("src/Report.html", "utf8");
  const runs = [];
  function sample(metadata = {}, fields = {}, measurement = {}) {
    const id = String(runs.length + 1);
    const metric = { Name: "Zeit", Unit: "ns/Chunk", N: 3, Median: 1, SD: 0, ...measurement };
    const row = { Edge: 8, Pattern: "Sparse", Type: "bool", Operation: "CountSetBits",
      Variant: "Binary", Seed: "offset=0", Metrics: [metric], Warnings: [], ...fields };
    runs.push({ Profile: "P3 · Kurzdiagnose", Hardware: "A", Runtime: "B", Revision: "C",
      Method: "D", Id: id, Hash: id, Imports: [id], Utc: new Date(runs.length * 1000).toISOString(),
      Rows: [row], ...metadata });
  }
  sample();
  sample({}, {}, { Median: 2 });
  for (const field of ["Hardware", "Runtime", "Revision", "Method", "Profile"])
    sample({ [field]: "P4 · Pilot" });
  sample({}, { Seed: "offset=1" });
  sample({}, { Excluded: true });
  sample({}, { Variant: "Full" });
  sample({}, {}, { Median: null });
  sample({}, {}, { Unit: "ns/Zelle" });

  const browser = await chromium.launch({ executablePath: process.env.CHROME });
  try {
    const page = await browser.newPage({ offline: true });
    const errors = [];
    page.on("pageerror", e => errors.push(e.message));
    page.on("request", r => errors.push(r.url()));
    page.setDefaultTimeout(5000);
    await page.setContent(template.replace("/*ARCHIVE*/", JSON.stringify({ Runs: runs, Issues: [] })));
    assert.ok(await page.locator("#pending").isVisible());
    await page.locator("section button").first().click();
    const trend = page.locator("dialog table").last();
    assert.deepEqual(await trend.locator("td.num").allTextContents(), ["1", "2"]);
    assert.deepEqual(await trend.locator(".track i").evaluateAll(bars => bars.map(b => b.style.width)), ["50%", "100%"]);
    const details = await page.locator("dialog").innerText();
    for (const reason of ["Hardware", "Runtime", "Revision", "Messverfahren", "Profil", "Seed",
      "ausgeschlossen", "Messwert fehlt", "Einheit"]) assert.ok(details.includes(reason), reason);
    assert.deepEqual(errors, []);
    console.log("OK · 2/12 synthetic points comparable · Chromium", browser.version());
  } finally {
    await browser.close();
  }
}

verify().catch(error => { console.error(error); process.exitCode = 1; });
