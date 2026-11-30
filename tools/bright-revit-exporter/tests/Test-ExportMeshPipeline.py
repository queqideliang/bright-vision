"""Run exact production adapter/replay members without starting Revit or a GUI."""
import argparse
import hashlib
import json
import os
import re
import subprocess
from pathlib import Path

TESTS = Path(__file__).resolve().parent
SOURCE = TESTS.parent
ROOT = SOURCE.parent.parent

def sha(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()

def member(text, signature):
    start = text.index(signature, text.index('internal sealed class ExportContext :'))
    brace = text.index('{', start)
    tokens = re.compile(r'//[^\n]*|/\*[\s\S]*?\*/|@"(?:""|[^"])*"|"(?:\\.|[^"\\])*"|\'(?:\\.|[^\'\\])*\'|[{}]')
    depth = 0
    for match in tokens.finditer(text, brace):
        if match[0] == '{': depth += 1
        elif match[0] == '}':
            depth -= 1
            if depth == 0:
                return text[start:match.end()]
    raise ValueError('Unclosed production member ' + signature)

def run():
    parser = argparse.ArgumentParser()
    parser.add_argument('--output', required=True)
    args = parser.parse_args()
    output = Path(args.output).resolve()
    assert output.is_relative_to(ROOT) and not output.exists(), 'Use a fresh workspace output directory'
    output.mkdir(parents=True)
    production = (SOURCE / 'RevitApp.cs').read_text(encoding='utf-8-sig')
    signatures = ['public RenderNodeAction OnInstanceBegin(', 'public void OnInstanceEnd(',
                  'public RenderNodeAction OnFaceBegin(', 'public void OnFaceEnd(', 'public void OnPolymesh(',
                  'private void AppendNativeMesh(', 'private InstanceFrame ActiveCapture(',
                  'private void InvalidateInstanceCapture(', 'private void EnsureNotReplayed(',
                  'private void AppendMesh(', 'private void FlushGeometry(', 'private void WriteGeometryBatch(',
                  'private double[] CurrentMatrix(', 'private static double[] Matrix(', 'private sealed class ElementFrame', 'private sealed class InstanceFrame']
    bodies = [member(production, signature) for signature in signatures]
    template = (TESTS / 'ExportMeshPipelineSlice.cs').read_text(encoding='utf-8-sig')
    generated = output / 'ExportMeshPipelineSlice.generated.cs'
    generated.write_text(template.replace('/*PRODUCTION_MEMBERS*/', '\n'.join(bodies)), encoding='utf-8')
    names = ['Json.cs', 'ExportCapacityPolicy.cs', 'PackageWriter.cs', 'GeometryBatchBuffer.cs', 'ExactVertexWeld.cs',
             'DocumentIdentity.cs', 'InstanceGeometryCache.cs', 'NativeFaceResultCache.cs', 'RevitMeshStream.cs', 'RevitInstancePlanner.cs']
    sources = [SOURCE / name for name in names] + [TESTS / 'ExportMeshPipelineApiStubs.cs', generated, TESTS / 'ExportMeshPipelineFixture.cs']
    inputs = sources + [SOURCE / 'RevitApp.cs', TESTS / 'ExportMeshPipelineSlice.cs', Path(__file__)]
    records = [dict(path=str(path), sha256=sha(path)) for path in inputs]
    framework = ROOT / 'tools/revit-reference-cache/framework/net45'
    compiler = Path(os.environ['WINDIR']) / 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
    executable = output / 'ExportMeshPipelineFixture.exe'
    refs = ['mscorlib.dll', 'System.dll', 'System.Core.dll', 'System.IO.Compression.dll', 'System.IO.Compression.FileSystem.dll', 'System.Web.Extensions.dll']
    command = [str(compiler), '/nologo', '/noconfig', '/target:exe', '/platform:x64', '/optimize+', '/codepage:65001',
               '/langversion:5', '/nostdlib+', '/nowarn:0649,0414', '/out:' + str(executable)]
    command += ['/reference:' + str(framework / name) for name in refs] + [str(path) for path in sources]
    log = []
    try:
        for command in (command, [str(executable), str(output)]):
            result = subprocess.run(command, capture_output=True, timeout=60, creationflags=subprocess.CREATE_NO_WINDOW)
            log.append(result.stdout.decode('utf-8', errors='replace') + result.stderr.decode('utf-8', errors='replace'))
            if result.returncode:
                raise RuntimeError('Compilation or fixture failed, see run.log')
        assert all(sha(item['path']) == item['sha256'] for item in records), 'Input drift during test'
        report = json.loads((output / 'fixture-report.json').read_text(encoding='utf-8'))
        report.update(schema='BV.ExportMeshPipelineSliceAcceptance/1', sources=records,
                      extractedMembers=[dict(signature=s, sha256=hashlib.sha256(b.encode()).hexdigest()) for s, b in zip(signatures, bodies)],
                      assemblySha256=sha(executable), desktopInput=False, visibleWindowShown=False,
                      nativeApiSubstitutes=True, fullExportContextExecuted=False)
        (output / 'report.json').write_text(json.dumps(report, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
        print(json.dumps(dict(result=report['result'], checks=report['checks'], report=str(output / 'report.json'))))
    finally:
        (output / 'run.log').write_text('\n'.join(log), encoding='utf-8')

if __name__ == '__main__':
    run()
