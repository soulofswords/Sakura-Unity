import json
import tempfile
import unittest
from pathlib import Path
import importlib.util

import scan_model_folders as scan
spec = importlib.util.spec_from_file_location("converter_under_test", Path(__file__).with_name("vrm_pmx_convert.py"))
convert = importlib.util.module_from_spec(spec)
spec.loader.exec_module(convert)


class FolderTests(unittest.TestCase):
    def test_repair_recovers_chinese_zip_names_both_directions(self):
        backend = Path(__file__).resolve().parents[2] / 'Sakura' / 'pmx_texture_repair.py'
        if not backend.is_file():
            self.skipTest("Requires the Sakura backend")
        from PIL import Image
        spec = importlib.util.spec_from_file_location('package_repair', backend)
        repair = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(repair)
        for encoding in ('gb18030', 'big5', 'utf8'):
            correct = '衣服.png'
            mangled = correct.encode(encoding).decode('cp437')
            for original, actual in ((correct, mangled), (mangled, correct)):
                with self.subTest(original=original), tempfile.TemporaryDirectory() as root:
                    folder = Path(root)
                    image = Image.new('RGB', (4,4))
                    image.save(folder/actual)
                    package = folder/'avatar.pmx'
                    finder = repair.PackageTextures(package)
                    self.assertEqual(actual, finder.recover('tex/'+original)['resolved'])
                    self.assertIsNone(finder.recover('../'+original))
                    self.assertIsNone(finder.recover('C:/'+original))
                    (folder/'other').mkdir()
                    image.save(folder/'other'/actual)
                    self.assertIsNone(repair.PackageTextures(package).recover(original))


    def test_restore_live2d_missing_expressions_only_in_repair_mode(self):
        with tempfile.TemporaryDirectory() as root:
            folder = Path(root)
            expr = folder / 'expressions'
            expr.mkdir()
            (expr/'hi.exp3.json').write_text('{"Parameters":[]}')
            manifest = folder/'x.model3.json'
            (folder/'x.moc3').write_bytes(b'moc')
            (folder/'x.png').write_bytes(b'png')
            manifest.write_text(json.dumps(dict(FileReferences=dict(Moc='x.moc3',Textures=['x.png'],
                Expressions=[dict(File='hi.exp3.json')]))))
            self.assertEqual(scan.inspect(manifest,None)[0],'fix')
            self.assertFalse((folder/'hi.exp3.json').exists())
            self.assertEqual(scan.inspect(manifest,None,True)[0],'repaired')
            self.assertEqual(scan.inspect(manifest,None)[0],'ok')

    def test_texture_override_respects_slot_and_shared_toon(self):
        with tempfile.TemporaryDirectory() as root:
            folder = Path(root).resolve()
            (folder/'new.png').write_bytes(b'image')
            (folder/'textures.json').write_text(json.dumps(dict(textures={'OLD.png':'new.png'},
                materials={'MODEL.pmx':{'0':{'toon':'new.png'}}})))
            model=dict(textures=['old.png'],materials=[dict(tex=0,sph=-1,toon=1,toon_flag=1)])
            convert.apply_texture_overrides(folder/'model.pmx',model)
            self.assertEqual(model['textures'],['old.png','new.png'])
            self.assertEqual(model['materials'][0],dict(tex=1,sph=-1,toon=1,toon_flag=0))
            (folder/'textures.json').write_text(json.dumps(dict(textures={'old.png':'../bad.png'})))
            model['materials'][0]['tex']=0
            with self.assertRaises(ValueError):
                convert.apply_texture_overrides(folder/'model.pmx',model)

    def test_loop_and_missing_parent_fix_without_reordering(self):
        bones = [dict(parent=i) for i in (1,2,0,-1,100)]
        self.assertEqual(convert.repair_parent_chains(bones),[2,4])
        self.assertEqual([x['parent'] for x in bones],[1,2,-1,-1,-1])
        self.assertEqual(convert.repair_parent_chains(bones),[])

    def test_recursion_skips_links_and_unrelated_files(self):
        with tempfile.TemporaryDirectory() as root:
            folder = Path(root)
            sub=folder/'folder'
            sub.mkdir()
            for name in ('A.pmx','B.VRM','C.model3.json','D.json'):
                (sub/name).touch()
            try:
                (folder/'link').symlink_to(sub,target_is_directory=True)
            except OSError:
                pass
            self.assertEqual(sorted(p.name for p,e in scan.files(folder)),['A.pmx','B.VRM','C.model3.json'])

    def test_repair_ambiguous_and_misencoded(self):
        try:
            from PIL import Image
        except ImportError:
            self.skipTest("Pillow not installed")
        with tempfile.TemporaryDirectory() as root:
            folder = Path(root)
            image = Image.new('RGB',(2,2))
            image.save(folder/'┴│.png')
            self.assertEqual(scan.recover_name(folder,'脸.png'),'┴│.png')
            for name in ('tex','other'):
                (folder/name).mkdir()
                image.save(folder/name/'foo.png')
            self.assertIsNone(scan.recover_name(folder,'assets/foo.png'))
            self.assertIsNone(scan.recover_name(folder,'../foo.png'))
