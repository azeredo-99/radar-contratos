import sys, re, json, collections as C
sys.path.insert(0, sys.argv[2]); from profile_year import contratos, nif_ok
k = C.Counter(); ex = C.defaultdict(list); pessoas = 0; proc_ad = C.Counter(); loc = C.Counter(); conc = C.Counter()
for c in contratos(sys.argv[1]):
    proc_ad[c.get("tipoprocedimento")] += 1
    for x in c.get("localExecucao") or []: loc[x.count(",")] += 1
    conc[type(c.get("concorrentes")).__name__] += 1
    for e in c.get("adjudicatarios") or []:
        n = (e.get("nifEntContrato") or "").strip(); p = e.get("codPaisEntContrato")
        if nif_ok(n): continue
        t = "traço" if n in ("-", "") else ("9 dígitos, dígito de controlo errado" if re.fullmatch(r"\d{9}", n) else ("estrangeiro" if p not in (None, "PRT") else "outro formato"))
        k[t] += 1
        if len(ex[t]) < 4: ex[t].append((n[:20], p, (e.get("descEntContrato") or "")[:40]))
print(json.dumps({"nif_invalido": k, "exemplos": ex, "procedimentos": proc_ad.most_common(8), "localExecucao_virgulas": loc, "concorrentes_tipo": conc}, ensure_ascii=False, indent=0))
