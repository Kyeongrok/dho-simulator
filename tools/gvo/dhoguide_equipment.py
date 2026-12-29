"""dhoguide.kr 장비품 목록 사본(172쪽)을 풀어 한 표로 만들고, 게임의 장비 자료와 견준다.

    python tools\\gvo\\dhoguide_equipment.py            # 견준 것만 본다
    python tools\\gvo\\dhoguide_equipment.py --write    # data\\extracted\\equipment-dhoguide.json · gear-boosts-dhoguide.json 을 쓴다

받지는 않는다 — 사본 data\\extracted\\wiki\\dhoguide-list-equipment-<쪽>.html 을 푼다(2026-10-11 에 dhoguide_list.py 로 받은 것).
표의 칸: 번호 · 이름(성별 기호) · 분류 · 내구 · 공격 · 방어 · 복장 · 변장 · 스킬(이름 랭크, …) · 장비효과.
"""
import glob
import html
import json
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
EXTRACTED = os.path.join(ROOT, 'data', 'extracted')


def text(cell):
    return re.sub(r'\s+', ' ', html.unescape(re.sub('<[^>]+>', '', cell))).strip()


def number(cell):
    value = text(cell).replace(',', '')
    return int(value) if re.fullmatch(r'-?\d+', value) else 0


def rows():
    found = {}
    for path in glob.glob(os.path.join(EXTRACTED, 'wiki', 'dhoguide-list-equipment-*.html')):
        page = open(path, encoding='utf-8', errors='replace').read()
        for site_id, body in re.findall(r'<tr id="item-(\d+)"[^>]*>(.*?)</tr>', page, re.S):
            cells = re.findall(r'<td[^>]*>(.*?)</td>', body, re.S)
            if len(cells) < 10:
                continue
            name = text(cells[1])
            sex = '♂♀' if '♂' in name and '♀' in name else '♂' if '♂' in name else '♀' if '♀' in name else ''
            name = name.replace('♂', '').replace('♀', '').strip()
            skills = [[text(n), int(r)] for n, r in re.findall(r'<a[^>]*>(.*?)</a>\s*(\d+)', cells[8], re.S)]
            effect = text(cells[9])
            found[int(site_id)] = {
                "SiteId": int(site_id), "Name": name, "Sex": sex, "Kind": text(cells[2]), "Durability": number(cells[3]), "Attack": number(cells[4]),
                "Defense": number(cells[5]), "Dress": number(cells[6]), "Disguise": number(cells[7]), "Skills": skills, "Effect": '' if effect == '-' else effect,
            }
    return [found[k] for k in sorted(found)]


def main():
    site = rows()
    print('사이트의 장비품', len(site), '가지')
    kinds = {}
    for row in site:
        kinds[row["Kind"]] = kinds.get(row["Kind"], 0) + 1
    print('분류', kinds)

    gear = json.load(open(os.path.join(EXTRACTED, 'gear-items.json'), encoding='utf-8'))
    names = {}
    for item in gear:
        names.setdefault(item["Name"], []).append(item)
    site_names = {row["Name"] for row in site}
    missing = [row for row in site if row["Name"] not in names]
    print('게임 장비 자료', len(gear), '가지(이름', len(names), ')')
    print('사이트에만 있는 이름', len(missing), '/ 게임에만 있는 이름', len([n for n in names if n not in site_names]))
    for row in missing[:40]:
        print('  사이트에만:', row["SiteId"], row["Name"], row["Kind"])

    # 같은 이름이 하나씩뿐인 것만 값이 같은지 견준다
    site_by_name = {}
    for row in site:
        site_by_name.setdefault(row["Name"], []).append(row)
    # 게임의 Stats = [공격, 방어, 복장, 변장, 내구]
    same = differ = 0
    for name, items in names.items():
        if len(items) != 1 or len(site_by_name.get(name, [])) != 1:
            continue
        same += 1
        row = site_by_name[name][0]
        differ += tuple(items[0]["Stats"]) != (row["Attack"], row["Defense"], row["Dress"], row["Disguise"], row["Durability"])
    print('이름이 하나씩 맞는 것', same, '— 능력치가 다른 것', differ)
    boosts = json.load(open(os.path.join(EXTRACTED, 'gear-boosts-gvdb.json'), encoding='utf-8'))
    with_skills = [row for row in site if row["Skills"]]
    print('사이트에서 스킬이 붙은 것', len(with_skills), '/ 게임의 부스트 자료가 있는 장비', len(boosts))

    # 게임에 부스트 자료가 없는 장비를 채울 것 — 이름이 같고 능력치(공격 · 방어 · 복장 · 변장 · 내구)까지 같은 줄만(이름이 하나뿐이면 능력치가 달라도),
    # 같은 이름의 줄들이 스킬이 서로 다르면 뺀다. 이미 있는 자료는 건드리지 않는다(게임이 읽을 때도 빈 장비에만 넣는다)
    have = set(boosts)
    for extra in (os.path.join(EXTRACTED, 'gear-boosts.json'), os.path.join(ROOT, 'data', 'gear-boosts.json')):
        if os.path.exists(extra):
            have |= set(json.load(open(extra, encoding='utf-8')))
    skill_ids = {s["Name"]: s["Id"] for s in json.load(open(os.path.join(EXTRACTED, 'skills.json'), encoding='utf-8'))}
    fill = {}
    for item in gear:
        listed = site_by_name.get(item["Name"])
        if not listed or str(item["Id"]) in have:
            continue
        stats = tuple(item["Stats"])
        alike = [r for r in listed if (r["Attack"], r["Defense"], r["Dress"], r["Disguise"], r["Durability"]) == stats] or (listed if len(listed) == 1 else [])
        if len({json.dumps(sorted(r["Skills"]), ensure_ascii=False) for r in alike}) != 1:
            continue
        gained = alike[0]["Skills"]
        if gained and all(name in skill_ids for name, _ in gained):
            fill[str(item["Id"])] = {str(skill_ids[name]): rank for name, rank in gained}
    print('부스트가 비어 있어 사이트 값으로 채울 장비', len(fill), '가지')

    if '--write' in sys.argv:
        out = os.path.join(EXTRACTED, 'equipment-dhoguide.json')
        with open(out, 'w', encoding='utf-8', newline='\n') as f:
            json.dump(site, f, ensure_ascii=False, indent=0)
        print(out)
        out = os.path.join(EXTRACTED, 'gear-boosts-dhoguide.json')
        with open(out, 'w', encoding='utf-8', newline='\n') as f:
            json.dump(fill, f, ensure_ascii=False, indent=0, sort_keys=True)
        print(out)


if __name__ == '__main__':
    sys.stdout.reconfigure(encoding='utf-8')
    main()
