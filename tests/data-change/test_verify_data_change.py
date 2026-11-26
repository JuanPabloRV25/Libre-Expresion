from pathlib import Path
import importlib.util, hashlib, json, tempfile, unittest, copy, os

spec=importlib.util.spec_from_file_location('gate',Path(__file__).resolve().parents[2]/'tools/verify-data-change.py')
gate=importlib.util.module_from_spec(spec);spec.loader.exec_module(gate)

class DeliveryGateTests(unittest.TestCase):
    def setUp(self):
        parent=os.environ.get('PORTAL_TEST_TMP')
        self.temp=tempfile.TemporaryDirectory(dir=parent);self.root=Path(self.temp.name).resolve()
        if parent:self.assertEqual(self.root.parent,Path(parent).resolve())
        def file(name,value):
            p=self.root/name;p.write_text(value,encoding='utf-8');return {'path':name,'sha256':gate.digest(p)}
        expected=file('expected.json','[{"row":18,"type":"RM01","amount":"1548000"}]')
        observed=file('observed.json','[{"row":18,"type":"RM01","amount":"1548000"}]')
        reader=file('reader.py','read_original_cells_independently = True')
        self.receipt={'version':1,'mode':'data','codeSha256':'code','contract':file('contract.json','{}'),
            'impact':[{'name':'table/API/export','reason':'document fields change'}],
            'sources':[file('original-fixture.json','{"A18":"2026-08-25"}')],
            'relevantSheets':['source:REMISIONES'],
            'coverage':[{'sourceSha256':'source','sheet':'REMISIONES','disposition':'compared','reason':'full affected fixture','expectedRows':1,'accountedRows':1}],
            'comparisons':[{'id':'rmfc','expected':expected,'observed':observed,'independentReader':reader,'expectedMethod':'original-cells-independent'}],
            'criteria':[{'id':'C2','reason':'documents agree','status':'passed','comparisons':['rmfc']}],
            'tests':[{'status':'passed','format':'browser','required':True,'evidence':file('tests.json','{"status":"passed","checks":["test"],"failures":[]}')}],
            'unresolvedCritical':[]}
    def tearDown(self):self.temp.cleanup()
    def check(self):return gate.verify(self.receipt,self.root,'code')
    def test_accepts_pinned_independent_comparison(self):self.assertEqual([],self.check())
    def test_rejects_omitted_sheet(self):self.receipt['coverage']=[];self.assertTrue(self.check())
    def test_rejects_shifted_type_and_amount_despite_a_passed_checkbox(self):
        p=self.root/'observed.json';p.write_text('[{"row":18,"type":"46259","amount":"50000"}]')
        self.receipt['comparisons'][0]['observed']['sha256']=gate.digest(p);self.assertTrue(self.check())
    def test_rejects_self_comparison(self):
        self.receipt['comparisons'][0]['observed']=copy.deepcopy(self.receipt['comparisons'][0]['expected']);self.assertTrue(self.check())
    def test_rejects_unbound_code(self):self.receipt['codeSha256']='old';self.assertTrue(self.check())
    def test_rejects_a_criterion_without_evidence(self):self.receipt['criteria'][0]['comparisons']=[];self.assertTrue(self.check())
    def test_rejects_required_skipped_test(self):self.receipt['tests'][0]['status']='skipped';self.assertTrue(self.check())
    def test_rejects_changed_original(self):(self.root/'original-fixture.json').write_text('changed');self.assertTrue(self.check())
    def test_rejects_missing_independent_method(self):self.receipt['comparisons'][0]['expectedMethod']='import-manifest';self.assertTrue(self.check())
    def test_accepts_bounded_presentation_evidence(self):
        self.receipt.update(mode='presentation',sources=[],coverage=[],relevantSheets=[])
        self.receipt['comparisons'][0]['expectedMethod']='reviewed-ui-contract';self.assertEqual([],self.check())

if __name__=='__main__':unittest.main()
