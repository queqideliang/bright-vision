import importlib.util
import json
from pathlib import Path
import struct
import tempfile
import unittest
import zipfile

spec = importlib.util.spec_from_file_location('converter', Path(__file__).resolve().parents[1] / 'scripts/convert-geometry-binary.py')
converter = importlib.util.module_from_spec(spec)
spec.loader.exec_module(converter)


class ConversionTests(unittest.TestCase):
    def test_negative_zero_and_integral_float_indices(self):
        geometry = json.loads('{"type":"MESH","positions":[-0,0,0,1,0,0,0,1,0],"indices":[-0,1.0,2]}', parse_int=converter.json_number_integer)
        record = converter.encode('\ufeffid', geometry)
        id_size = struct.unpack_from('<I', record, 4)[0]
        offset = ((32 + id_size + 7) // 8) * 8
        self.assertEqual(record[32:32 + id_size].decode('utf8'), '\ufeffid')
        self.assertEqual(record[offset:offset + 8].hex(), '0000000000000080')
        self.assertEqual(struct.unpack_from('<3I', record, offset + 9 * 8), (0, 1, 2))

    def test_conversion_keeps_unselected_files_and_never_overwrites(self):
        with tempfile.TemporaryDirectory() as directory:
            source = Path(directory) / 'source.zip'
            target = Path(directory) / 'target.zip'
            raw = b'{"g":{"type":"MESH","positions":[0,0,0,1,0,0,0,1,0],"indices":[0,1,2]}}'
            with zipfile.ZipFile(source, 'w') as archive:
                archive.writestr('manifest.json', '{"sourceDocument":"source","lengthUnit":"m"}')
                archive.writestr('geometries/g.json', raw)
                archive.writestr('geometries/unused/nested.json', b'inert unrelated content')
                archive.writestr('properties/p.json', b'{"p":{"a":"value"}}')
            source_bytes = source.read_bytes()
            result = converter.convert(source, target)
            self.assertEqual(result['geometries'], 1)
            with zipfile.ZipFile(target) as archive:
                self.assertNotIn('geometries/g.json', archive.namelist())
                self.assertEqual(archive.read('geometries/unused/nested.json'), b'inert unrelated content')
                self.assertEqual(archive.read('properties/p.json'), b'{"p":{"a":"value"}}')
                self.assertEqual(json.loads(archive.read('manifest.json'))['sourceDocument'], 'source')
            target_bytes = target.read_bytes()
            with self.assertRaises(ValueError):
                converter.convert(source, target)
            self.assertEqual(source.read_bytes(), source_bytes)
            self.assertEqual(target.read_bytes(), target_bytes)
            self.assertFalse(list(Path(directory).glob('*.tmp')))

    def test_invalid_indices_and_duplicate_keys_are_rejected(self):
        value = {'type': 'MESH', 'positions': [0] * 9, 'indices': [0, 1, 2.5]}
        with self.assertRaises(ValueError):
            converter.encode('id', value)
        with self.assertRaises(ValueError):
            json.loads('{"g":1,"g":2}', object_pairs_hook=converter.unique_object)


if __name__ == '__main__':
    unittest.main()
