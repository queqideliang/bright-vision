const baseFiles = ['Bright.Vision.Revit.dll', 'Bright.Vision.addin', 'Bright.Vision.LICENSE', 'Bright.Vision.NOTICE'];
const converterFiles = ['Bright.Vision.Converter.node.exe', 'Bright.Vision.Converter.cjs', 'Bright.Vision.Converter.json', 'Bright.Vision.Converter.LICENSE'];

export function revitPayloadLayout(version) {
  if (version !== '1.15.6' && version !== '1.15.7') throw new Error('Unsupported Revit component version.');
  const shared = version === '1.15.7';
  const names = shared ? [...baseFiles, ...converterFiles] : baseFiles;
  return {
    schemaVersion: shared ? 3 : 2, moduleFileCount: shared ? 70 : 66, names,
    path(id, name) { return 'payload/' + (shared && converterFiles.includes(name) ? 'shared-scv' : id) + '/' + name; },
    limit(name) { return name === 'Bright.Vision.Converter.node.exe' ? 100 * 1024 * 1024 : 16 * 1024 * 1024; },
    isConverter(name) { return shared && converterFiles.includes(name); },
  };
}
