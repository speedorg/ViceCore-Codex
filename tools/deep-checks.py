"""Run the finite recovery model and focused mutation checks outside normal PR builds."""
import json
import subprocess
import tempfile
from collections import Counter
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]


def mutations(output, project, target):
    subprocess.run([
        "dotnet", "dnx", "dotnet-stryker@5.2.0", "--yes", "--", "--skip-version-check",
        "--test-runner", "mtp", "-c", "2", "-p", project + ".csproj", "-m", target,
        "-r", "Json", "-r", "ClearText", "-O", output,
    ], cwd=ROOT / "tests/Checks", check=True)
    files = json.loads((output / "reports/mutation-report.json").read_text())["files"]
    counts = Counter(m["status"] for file in files.values() for m in file["mutants"])
    print(project, dict(counts), flush=True)
    failures = counts.keys() - {"Killed", "Ignored", "CompileError"}
    if not counts["Killed"] or failures:
        for path, file in files.items():
            for m in file["mutants"]:
                if m["status"] in failures:
                    print(path, m["location"]["start"], m["status"], m["mutatorName"])
        raise SystemExit("Inspect surviving, uncovered or inconclusive mutations")


with tempfile.TemporaryDirectory() as folder:
    tmp = Path(folder)
    subprocess.run([
        "npx", "--yes", "--package=@informalsystems/quint@0.35.1", "quint", "verify",
        ROOT / "tests/Recovery.qnt", "--backend=tlc", "--invariant=safe",
    ], cwd=tmp, check=True)
    mutations(tmp / "status", "Status", "**/StatusFile.cs")
    # Stryker selects character spans. Keep the news and snapshot policy independent of proof generation.
    code = (ROOT / "src/Contract/CityGate.cs").read_text()
    ranges = [("public int ApplyPage", "public Challenge Begin"),
              ("public void AcceptSnapshot", "public static byte[] ProofPayload")]
    spans = "".join(f"{{{code.index(start)}..{code.index(end)}}}" for start, end in ranges)
    mutations(tmp / "gate", "Contract", "**/CityGate.cs" + spans)
