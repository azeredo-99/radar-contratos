"""Perfil de um ficheiro anual do Portal BASE (ZIP com um array JSON), lido em streaming."""
import json, sys, zipfile, re, pickle, codecs, io, collections as C, time

def contratos(path):
    """Lê o array JSON por blocos, sem carregar o ficheiro todo; avança com um índice em vez de copiar o buffer."""
    z = zipfile.ZipFile(path)
    ws = re.compile(r"[\s,]*")
    with z.open(z.infolist()[0]) as fh:
        raw = io.TextIOWrapper(fh, encoding="utf-8")
        dec = json.JSONDecoder(); buf = raw.read(1 << 22).lstrip(); assert buf[0] == "["; i = 1; eof = False
        while True:
            i = ws.match(buf, i).end()
            if i < len(buf) and buf[i] == "]": return
            try:
                obj, j = dec.raw_decode(buf, i)
            except json.JSONDecodeError:
                if eof: raise
                more = raw.read(1 << 22); eof = not more
                buf = buf[i:] + more; i = 0
                continue
            yield obj; i = j

def nif_ok(n):
    if not re.fullmatch(r"\d{9}", n or ""): return False
    s = sum(int(d) * (9 - i) for i, d in enumerate(n[:8])); c = 11 - s % 11
    return (0 if c >= 10 else c) == int(n[8])

def vazio(v): return v is None or v == "" or v == [] or v == {}

if __name__ == "__main__":
    t0 = time.time(); path, out = sys.argv[1], sys.argv[2]
    n = 0; empty = C.Counter(); types = C.defaultdict(C.Counter); keys = C.Counter()
    cat = {k: C.Counter() for k in ("tipoprocedimento", "tipoContrato", "regime", "Ano", "estadoContrato", "fundamentacao", "ProcedimentoCentralizado", "ocorrencias", "TipoAnuncio")}
    ids = C.Counter(); proc = C.Counter(); names = C.defaultdict(C.Counter); nifs = C.Counter()
    price = C.Counter(); years = C.defaultdict(C.Counter); nadj = C.Counter(); cpvfmt = C.Counter(); lots = C.Counter()
    precos = []; exemplos = {}
    for c in contratos(path):
        n += 1; keys.update(c.keys())
        for k, v in c.items():
            types[k][type(v).__name__] += 1
            if vazio(v): empty[k] += 1
        for k in cat:
            v = c.get(k); cat[k][json.dumps(v, ensure_ascii=False)[:90]] += 1
        ids[c.get("idcontrato")] += 1; proc[c.get("idprocedimento")] += 1
        for role in ("adjudicante", "adjudicatarios"):
            for e in c.get(role) or []:
                nif = (e.get("nifEntContrato") or "").strip(); pais = e.get("codPaisEntContrato")
                kind = "vazio" if not nif else ("válido" if nif_ok(nif) else ("estrangeiro" if pais not in (None, "PRT") else "inválido"))
                nifs[(role, kind)] += 1
                if nif: names[nif][(e.get("descEntContrato") or "").strip()] += 1
                if kind == "inválido" and len(exemplos.setdefault("nif_invalido", [])) < 8: exemplos["nif_invalido"].append((nif, pais, e.get("descEntContrato")))
        nadj[min(len(c.get("adjudicatarios") or []), 5)] += 1
        p = c.get("precoContratual"); e = c.get("PrecoTotalEfetivo"); b = c.get("precoBaseProcedimento")
        price["contratual_zero_ou_vazio"] += (not p); price["efetivo_zero_ou_vazio"] += (not e); price["base_zero_ou_vazio"] += (not b)
        price["contratual_negativo"] += bool(p and p < 0)
        if p: precos.append(p)
        for d in ("dataPublicacao", "dataCelebracaoContrato", "dataFechoContrato", "dataDecisaoAdjudicacao"):
            v = c.get(d) or ""; years[d][v[:4] or "vazio"] += 1
        cpv = c.get("CPV")
        if isinstance(cpv, list):
            for x in cpv: cpvfmt[re.sub(r"\d", "9", str(x))[:40]] += 1
        else: cpvfmt[type(cpv).__name__] += 1
        lots[min(len(c.get("Lotes") or []), 5)] += 1
        if n == 1: exemplos["primeiro"] = c
    precos.sort()
    q = lambda f: precos[int(f * (len(precos) - 1))] if precos else None
    var = [len(v) for v in names.values()]
    res = dict(ficheiro=path, contratos=n, segundos=round(time.time() - t0, 1), chaves=dict(keys), vazios={k: round(empty[k] / n * 100, 1) for k in keys},
      tipos={k: dict(v) for k, v in types.items()}, categorias={k: v.most_common(25) for k, v in cat.items()},
      idcontrato_repetidos=sum(1 for v in ids.values() if v > 1), procedimentos=len(proc), contratos_por_procedimento_max=max(proc.values()),
      nifs={f"{a}|{b}": v for (a, b), v in nifs.items()}, entidades_distintas=len(names),
      nomes_por_nif={"1": sum(v == 1 for v in var), "2": sum(v == 2 for v in var), "3-5": sum(3 <= v <= 5 for v in var), "6+": sum(v >= 6 for v in var)},
      nif_mais_nomes=[(k, len(v), v.most_common(6)) for k, v in sorted(names.items(), key=lambda kv: -len(kv[1]))[:5]],
      precos=dict(price), precos_quantis={f: q(f) for f in (0.01, 0.25, 0.5, 0.75, 0.9, 0.99, 0.999)}, preco_max=precos[-1] if precos else None,
      anos={k: dict(sorted(v.items())) for k, v in years.items()}, adjudicatarios_por_contrato=dict(nadj), cpv_formato=cpvfmt.most_common(10), lotes=dict(lots), exemplos=exemplos)
    json.dump(res, open(out, "w", encoding="utf8"), ensure_ascii=False, indent=1, default=str)
    pickle.dump(set(ids), open(out + ".ids", "wb"))
    print("ok", path, n, res["segundos"], "s")
