"""PLAN-010 delivery gate. Receipts/private originals live outside Git.

Usage: python tools/verify-data-change.py PATH_TO_PRIVATE_RECEIPT
Each comparison points to independently produced, hashed JSON evidence; a
checkbox or an import manifest alone cannot satisfy a data acceptance criterion.
"""
from pathlib import Path
import hashlib, json, subprocess, sys, tarfile, xml.etree.ElementTree as ET

REPO=Path(__file__).resolve().parents[1]
def digest(path):return hashlib.sha256(path.read_bytes()).hexdigest()
def runtime_file(name):
    # Runtime + the delivery procedure. Test sources are pinned separately to
    # their actual runner; remote builds need not contain unrelated local tests.
    return (name.startswith(('backend/','frontend/src/','tools/','deploy/scripts/')) or name=='AGENTS.md') \
        and not name.endswith(('.spec.ts','.test.ts'))

def code_digest(repo=REPO):
    names=subprocess.check_output(['git','-C',str(repo),'ls-files','-co','--exclude-standard'],text=True).splitlines()
    names=sorted(set(n for n in names if runtime_file(n)))
    h=hashlib.sha256()
    for name in names:
        path=repo/name
        if path.is_file():
            h.update(name.encode());h.update(b'\0');h.update(hashlib.sha256(path.read_bytes().replace(b'\r\n',b'\n')).digest())
    return h.hexdigest()

def verify(receipt, base, current_code):
    errors=[]
    def require(value,message):
        if not value:errors.append(message)
    def pinned(entry):
        path=Path(entry.get('path',''));path=path if path.is_absolute() else base/path
        require(path.is_file(),f'Missing evidence: {path.name}')
        if not path.is_file():return None
        require(digest(path)==entry.get('sha256'),f'Evidence changed: {path.name}')
        return path
    require(receipt.get('version')==1,'Unknown receipt version')
    require(receipt.get('codeSha256')==current_code,'Code differs from the validated tree')
    require(receipt.get('mode') in ['data','presentation'],'Missing impact classification')
    contract=pinned(receipt.get('contract',{}))
    require(contract is not None,'Missing approved field/period contract')
    impacts=receipt.get('impact',[])
    require(bool(impacts),'Missing producer/consumer impact map')
    for impact in impacts:
        require(impact.get('name') and impact.get('reason'),'Unjustified consumer scope')
    archives=receipt.get('sources',[])
    if receipt.get('mode')=='data':require(bool(archives),'Data change has no original source evidence')
    for original in archives:
        path=pinned(original)
        if path and original.get('entries'):
            with tarfile.open(path) as archive:
                for name,expected in original['entries'].items():
                    stream=archive.extractfile(name)
                    require(stream is not None and hashlib.sha256(stream.read()).hexdigest()==expected,f'Original changed: {name}')
    coverage=receipt.get('coverage',[])
    if receipt.get('mode')=='data':require(bool(coverage),'Missing relevant sheet/row coverage')
    for sheet in coverage:
        require(sheet.get('sourceSha256') and sheet.get('sheet'),'Sheet provenance missing')
        require(sheet.get('disposition') in ['compared','retained','excluded'],'Unaccounted sheet')
        require(bool(sheet.get('reason')),'Missing coverage/exclusion rationale')
        if sheet.get('disposition')=='compared':
            require(sheet.get('expectedRows')==sheet.get('accountedRows'),'Relevant source rows omitted')
    expected_sheets=set(receipt.get('relevantSheets',[]))
    covered_sheets={s.get('sourceSha256','')+':'+s.get('sheet','') for s in coverage}
    require(expected_sheets<=covered_sheets,'A relevant sheet is missing from coverage')
    comparisons={}
    for comparison in receipt.get('comparisons',[]):
        a=pinned(comparison.get('expected',{}));b=pinned(comparison.get('observed',{}))
        reader=pinned(comparison.get('independentReader',{}))
        method='original-cells-independent' if receipt.get('mode')=='data' else 'reviewed-ui-contract'
        require(reader is not None and comparison.get('expectedMethod')==method,'Expected values are not independently sourced')
        require(a is not None and b is not None and a.resolve()!=b.resolve(),'Comparison reuses its own output as expected evidence')
        if a and b:
            left=json.loads(a.read_text(encoding='utf-8-sig'));right=json.loads(b.read_text(encoding='utf-8-sig'))
            require(isinstance(left,list) and len(left)>0,'Comparison contains no records')
            require(left==right,'Source/output records differ: '+comparison.get('id','unnamed'))
        comparisons[comparison.get('id')]=bool(a and b and reader)
    for case in receipt.get('criteria',[]):
        require(case.get('id') and case.get('reason'),'Missing acceptance criterion')
        require(case.get('status') in ['passed','source-exception'],'Acceptance criterion is unresolved')
        require(bool(case.get('comparisons')),'Criterion has no evidence references')
        require(all(comparisons.get(x,False) for x in case.get('comparisons',[])),'Criterion points to absent evidence')
        if case.get('status')=='source-exception':require(case.get('visibleExplanation') and case.get('sourceCoordinates'),'Source exception is hidden or untraceable')
    require(bool(receipt.get('criteria')),'Missing acceptance criteria')
    require(not receipt.get('unresolvedCritical'),'Critical differences remain unresolved')
    for test in receipt.get('tests',[]):
        evidence=pinned(test.get('evidence',{}))
        for source in test.get('sources',[]):pinned(source)
        require(evidence is not None,'Missing test result')
        require(test.get('status') in ['passed','skipped'],'Failed test')
        if test.get('status')=='skipped':require(not test.get('required') and bool(test.get('reason')),'Required test was skipped')
        elif evidence:
            if test.get('format')=='trx':
                counters=ET.parse(evidence).find('.//{*}Counters')
                require(counters is not None,'TRX has no test counters')
                if counters is not None:
                    require(int(counters.get('passed','0'))>0 and all(int(counters.get(k,'0'))==0 for k in ['failed','error','timeout','aborted']),'TRX does not prove passed tests')
                    if int(counters.get('notExecuted','0'))>0:require(bool(test.get('skipReason')),'TRX omissions are unexplained')
            elif test.get('format')=='vitest':
                result=json.loads(evidence.read_text(encoding='utf-8-sig'))
                require(result.get('success') is True and result.get('numPassedTests',0)>0 and result.get('numFailedTests',1)==0
                    and result.get('numFailedTestSuites',1)==0,'Vitest does not prove passed tests')
            elif test.get('format')=='browser':
                result=json.loads(evidence.read_text(encoding='utf-8-sig'))
                require(result.get('status')=='passed' and bool(result.get('checks')) and not result.get('failures'),'Browser checks did not pass')
            else:require(False,'Unsupported test evidence format')
    require(bool(receipt.get('tests')),'Missing tests for affected behavior')
    return errors

if __name__=='__main__':
    path=Path(sys.argv[1]).resolve()
    errors=verify(json.loads(path.read_text(encoding='utf-8-sig')),path.parent,code_digest())
    print(json.dumps({'status':'blocked' if errors else 'accepted','errors':errors},ensure_ascii=False))
    raise SystemExit(1 if errors else 0)
