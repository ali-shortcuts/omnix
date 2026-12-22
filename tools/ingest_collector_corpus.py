#!/usr/bin/env python3
"""Ingest dedicated collector corpus into OMNIX embedded corpus.
Idempotent by id; preserves source/license/cycle; maps each record to a
bundled skill + governed tool. No padding, no copied Microsoft prose."""
import json, pathlib, sys
root=pathlib.Path(__file__).resolve().parents[1]
target=root/'knowledge/excel-training-corpus.jsonl'
source=pathlib.Path(sys.argv[1] if len(sys.argv)>1 else '~/workspace/omnix-data-collector/corpus/office-training-corpus.jsonl').expanduser()
skill={
 'powerquery_function':'power-query-cleaning','powerquery_category':'power-query-cleaning',
 'dax_function':'pivot-analysis','dax_category':'pivot-analysis',
 'error_value':'error-diagnosis','conditional_formatting':'conditional-formatting',
 'conditional_formatting_rule_type':'conditional-formatting','data_validation_type':'data-validation',
 'data_validation_option':'data-validation','pivot_summarize_by':'pivot-analysis',
 'pivot_show_values_as':'pivot-analysis','chart_type':'chart-storytelling','chart_subtype':'chart-storytelling',
 'field_code':'word-document','builtin_style':'styles-formatting','style_type':'styles-formatting',
 'content_control':'form-design-word','section_break':'long-document',
 'animation':'presentation-design','motion_path':'presentation-design','transition':'presentation-design',
 'slide_layout':'presentation-design','autoshape':'infographic-slides'}
def route(r):
    k=r['kind']; app=r['app']
    if k in skill: s=skill[k]
    elif app=='Word': s='word-document'
    elif app=='PowerPoint': s='powerpoint-deck'
    elif k in ('number_format','number_format_code'): s='styles-formatting'
    else: s='excel-formulas'
    tool='show_office_tool' if k=='ribbon_idmso' else 'search_office_reference'
    return s,tool
existing=[json.loads(x) for x in target.read_text(encoding='utf-8').splitlines() if x.strip()]
ids={r['id'] for r in existing}; prompts={r['prompt_en'] for r in existing}; added=0
for line in source.read_text(encoding='utf-8').splitlines():
    if not line.strip(): continue
    r=json.loads(line)
    if r['id'] in ids: continue
    if r['prompt_en'] in prompts:  # same name, distinct kind: disambiguate
        r=dict(r); r['prompt_en']=r['prompt_en'][:-1]+f" (as {r['kind'].replace('_',' ')})?"
        r['prompt_fa']=r['prompt_fa']+f" ({r['kind']})"
    s,t=route(r)
    existing.append({'answer':r['answer_en'],'category':r['category'],'cycle':r['cycle'],
      'example':None,'expected_skill':s,'expected_tool':t,'guidance':r['guidance'],
      'host':r['app'],'id':r['id'],'kind':r['kind'],'license_note':r['license_note'],
      'name':r['name'],'prompt_en':r['prompt_en'],'prompt_fa':r['prompt_fa'],
      'source':r['source'],'version_gate':r['version_gate']})
    ids.add(r['id']); prompts.add(r['prompt_en']); added+=1
target.write_text(''.join(json.dumps(r,ensure_ascii=False,sort_keys=True)+'\n' for r in existing),encoding='utf-8')
print(f'added={added} total={len(existing)} bytes={target.stat().st_size}')
