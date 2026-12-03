// Generates a small synthetic corpus for end-to-end tests (no personal data).
import { mkdirSync, writeFileSync, copyFileSync, readdirSync } from "node:fs";
import { join, dirname } from "node:path";
import { fileURLToPath } from "node:url";

const here = dirname(fileURLToPath(import.meta.url));
export function makeFixtures(root) {
  const dirs = ["Docs/Reports", "Docs/Notes", "Pictures/Shapes", "Deep/a/b/c/d/e/f/g/h/i/j/k/l/m/n/o/p/q/r/s/a-very-long-folder-name-to-push-past-260-characters-in-total-length-xx"];
  for (const d of dirs) mkdirSync(join(root, d), { recursive: true });

  writeFileSync(join(root, "Docs/Reports/invoice-2019.txt"), "Quarterly invoice for consulting services.\n\nTotal due: 4,200 USD. 这是一份合同文件。\n");
  writeFileSync(join(root, "Docs/Notes/neuro-notes.md"), "# Lab notes\n\nTwo-photon calcium imaging of neurons in the mouse visual cortex.\nWe measured responses to drifting gratings.\n");
  writeFileSync(join(root, "Docs/Notes/recipe.html"), "<html><head><title>Grandma's apple pie</title></head><body><p>Bake the apple pie for 45 minutes.</p><script>alert(1)</script></body></html>");
  writeFileSync(join(root, "Docs/budget.csv"), "item,amount\nrent,1200\ngroceries,350\n");
  writeFileSync(join(root, Array(1).fill(dirs[3]).join("/"), "deep-file.txt"), "A file hidden deep inside many nested folders about telescopes.");
  writeFileSync(join(root, "Docs/Reports/calcium-report.pdf"), minimalPdf("Calcium imaging summary report"));

  const golden = join(here, "..", "..", "LocalSearch.Tests", "Golden", "images");
  for (const f of readdirSync(golden)) copyFileSync(join(golden, f), join(root, "Pictures/Shapes", f));
}

function minimalPdf(text) {
  const content = `BT /F1 24 Tf 72 720 Td (${text}) Tj ET`;
  const objs = [
    "<< /Type /Catalog /Pages 2 0 R >>",
    "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
    "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
    `<< /Length ${content.length} >>\nstream\n${content}\nendstream`,
    "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
  ];
  let out = "%PDF-1.4\n";
  const offsets = [];
  objs.forEach((o, i) => {
    offsets.push(out.length);
    out += `${i + 1} 0 obj\n${o}\nendobj\n`;
  });
  const xref = out.length;
  out += `xref\n0 ${objs.length + 1}\n0000000000 65535 f \n`;
  for (const off of offsets) out += `${String(off).padStart(10, "0")} 00000 n \n`;
  out += `trailer\n<< /Size ${objs.length + 1} /Root 1 0 R >>\nstartxref\n${xref}\n%%EOF\n`;
  return out;
}

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  const target = process.argv[2] ?? join(here, "..", ".fixture-corpus");
  makeFixtures(target);
  console.log(`fixtures written to ${target}`);
}
