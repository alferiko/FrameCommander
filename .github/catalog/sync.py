"""Build the English and Russian module listings. Only reviewed Git data is input."""
import argparse
import base64
import hashlib
import json
import re
import subprocess
import tempfile
from collections import Counter
from datetime import datetime
from html import escape
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
WEB = 'https://alferiko.github.io/FrameCommander/'
METHODS = {
    'auto': ('Two clicks', 'В два клика'),
    'wizard': ('Setup wizard', 'Мастер установки'),
    'manual': ('Manual', 'Вручную'),
    'unavailable': ('Unavailable', 'Недоступно'),
}
UNAVAILABLE = {'sippbox/frame-passthrough-pip'}
VERSION = r'\d{1,5}\.\d{1,5}\.\d{1,5}'


def checked_repo(name):
    if not re.fullmatch(r'[A-Za-z0-9-]+/[A-Za-z0-9_.-]+', name) or name.split('/')[1] in ('.', '..'):
        raise ValueError(f'Invalid GitHub repository {name!r}')
    return name.lower()


def catalog(data):
    entries = data['items']
    result = {checked_repo(item['repo']): item for item in entries}
    if not entries or len(entries) != len(result):
        raise ValueError('Empty catalog or duplicate repository')
    return result


def method(item):
    package = item.get('package')
    if item['repo'].lower() in UNAVAILABLE or (package and package.get('removalOnly')):
        return 'unavailable'
    if not package:
        return 'manual'
    return 'wizard' if package.get('kind', 'steam').startswith('wizard') else 'auto'


def check_ai(row):
    repo = row['repo']
    if type(row.get('aiFork', False)) is not bool or type(row.get('aiAssisted', False)) is not bool:
        raise ValueError(f'Invalid AI flags for {repo}')
    sources = row.get('aiSources', [])
    if not isinstance(sources, list) or (sources and not row.get('aiAssisted')):
        raise ValueError(f'Invalid AI sources for {repo}')
    for entry in sources:
        if not isinstance(entry, dict) or entry.get('source') not in ('readme', 'author', 'coauthor'):
            raise ValueError(f'Invalid AI attribution for {repo}')
        tool = entry.get('tool')
        if tool is not None and (not isinstance(tool, str) or not tool.strip() or not tool.isprintable()):
            raise ValueError(f'Invalid AI tool for {repo}')
        if type(entry.get('artwork', False)) is not bool or (entry.get('artwork') and entry['source'] != 'readme'):
            raise ValueError(f'Invalid artwork attribution for {repo}')
        if entry['source'] == 'readme':
            if entry.get('commit') is not None:
                raise ValueError(f'Unexpected README commit for {repo}')
        elif (not tool or not isinstance(entry.get('commit'), str)
              or not re.fullmatch('[a-fA-F0-9]{40}', entry['commit'])):
            raise ValueError(f'Invalid AI attribution commit for {repo}')


def signed_catalog(tag, baseline):
    # The latest release defines the trust anchor and the installer protocol.
    # An unshipped key or engine in main must not promote preview entries.
    channel = ROOT / 'catalog/channel.json'
    if tuple(map(int, tag[1:].split('.'))) < (0, 6, 9) or not channel.is_file():
        return None

    def tagged(path):
        return subprocess.check_output(['git', 'show', f'refs/tags/{tag}:{path}'],
                                       cwd=ROOT, stderr=subprocess.DEVNULL)

    try:
        if channel.is_symlink() or not 0 < channel.stat().st_size <= 4 << 20:
            raise ValueError('invalid channel size or path')
        engine = re.search(rb'^\s*internal const int CatalogEngine = ([0-9]+);', tagged('CommunityFeed.cs'), re.M)
        if not engine:
            raise ValueError('unknown installer protocol')
        packet = json.loads(channel.read_bytes())
        if set(packet) != {'payload', 'signature'}:
            raise ValueError('invalid envelope')
        data = base64.b64decode(packet['payload'], validate=True)
        with tempfile.TemporaryDirectory() as directory:
            key, signature = Path(directory) / 'key.pem', Path(directory) / 'signature'
            key.write_bytes(tagged('catalog/signing.pub'))
            signature.write_bytes(base64.b64decode(packet['signature'], validate=True))
            subprocess.run(['openssl', 'dgst', '-sha256', '-verify', str(key), '-signature', str(signature)],
                           input=data, capture_output=True, check=True, timeout=15)
        body = json.loads(data)
        revision = body['revision']
        published = body['published']
        if (type(body['schema']) is not int or body['schema'] != 1
                or type(body['engine']) is not int or body['engine'] != int(engine[1])
                or type(revision) is not int or not 1000010101 <= revision <= 9999123199
                or type(body['catalog']['revision']) is not int or body['catalog']['revision'] != revision
                or revision <= baseline or revision % 100 == 0
                or not re.fullmatch(r'[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]{1,7})?(?:Z|\+00:00)', published)):
            raise ValueError('incompatible catalog or revision')
        day = datetime.fromisoformat(published.replace('Z', '+00:00'))
        if revision // 100 != day.year * 10000 + day.month * 100 + day.day:
            raise ValueError('catalog date mismatch')
        return catalog(body['catalog'])
    except (OSError, subprocess.SubprocessError, KeyError, TypeError, ValueError, RecursionError):
        print(f'No compatible verified module update for {tag}. Using the bundled catalog.')
        return None


def load_data(tag):
    if not re.fullmatch('v' + VERSION, tag):
        raise ValueError('Expected a stable vX.Y.Z release')
    # Never run code from the release tag. Only read its bundled catalog.
    bundled = json.loads(subprocess.check_output(
        ['git', 'show', f'refs/tags/{tag}:catalog/community.json'], cwd=ROOT))
    raw = (ROOT / 'catalog/community.json').read_bytes().replace(b'\r\n', b'\n')
    release = signed_catalog(tag, bundled.get('revision', 0)) or catalog(bundled)
    current = catalog(json.loads(raw))
    translations = json.loads((ROOT / 'Modules/community.json').read_text('utf-8'))
    # The website announced some projects before their recipes shipped. Retire
    # these rows when they enter main so a later removal cannot bring them back.
    announcements = ROOT / '.github/catalog/announced.json'
    extra = json.loads(announcements.read_text('utf-8'))
    pending = {name: info for name, info in extra['pending'].items() if checked_repo(name) not in current}
    stats = extra.get('previousStats', {})
    if stats.get('baseSha256') != hashlib.sha256(raw).hexdigest():
        stats = {}
    remaining = {'pending': pending}
    if stats:
        remaining['previousStats'] = stats
    rows = []
    for key, entry in current.items():
        name = entry['repo']
        labels = translations[name]
        stars, downloads, approx = stats.get('counts', {}).get(
            name, [entry['stars'], entry['downloads'], entry.get('approximate', False)])
        rows.append(dict(repo=name, method=method(entry), stars=stars, downloads=downloads,
                         archived=entry.get('archived', False),
                         approximate=approx, aiAssisted=entry.get('aiAssisted', False),
                         aiSources=entry.get('aiSources', []), aiFork=entry.get('aiFork', False),
                         en=labels['en'], ru=labels['ru']))
    rows.extend(dict(values, repo=name) for name, values in pending.items())
    if len({checked_repo(row['repo']) for row in rows}) != len(rows):
        raise ValueError('Duplicate announced project')
    # A GitHub move does not turn a shipped module into a new one.
    def released_key(key):
        previous = current.get(key, {}).get('previousRepo')
        return checked_repo(previous) if previous and key not in release else key

    for row in rows:
        key = checked_repo(row['repo'])
        check_ai(row)
        row['stage'] = 'released' if released_key(key) in release else 'preview'
        if row['method'] not in METHODS or not all(type(row[k]) is int and row[k] >= 0 for k in ('stars','downloads')):
            raise ValueError(f'Invalid counters or installation method for {key}')
        for lang in ('en', 'ru'):
            for field in ('name', 'category', 'summary'):
                value = row[lang][field]
                if not isinstance(value, str) or not value.strip() or any(ord(c) < 32 for c in value):
                    raise ValueError(f'Invalid {lang} {field} for {key}')
    automatic = sum(method(release[released_key(key)]) == 'auto' and method(item) == 'auto'
                    for key, item in current.items() if released_key(key) in release)
    return rows, automatic, {announcements: json.dumps(remaining, ensure_ascii=False, indent=2)}


def replace_one(source, pattern, result):
    matches = list(re.finditer(pattern, source, flags=re.S))
    if len(matches) != 1:
        raise ValueError(f'Expected a single {pattern!r} region, found {len(matches)}')
    match, = matches
    return source[:match.start()] + result + source[match.end():]


def region(source, label, content):
    start, end = f'<!-- modules:{label} -->', '<!-- /modules -->'
    return replace_one(source, re.escape(start) + r'.*?' + re.escape(end), f'{start}\n{content}\n{end}')


def slug(category):
    return re.sub(r'\s+', '-', re.sub(r'[^\w -]', '', category).strip().lower())


def md(text):
    return re.sub(r'([\\|*_~\x60\[\]])', r'\\\1', escape(text, quote=False))


def icon(name):
    return f'<svg aria-hidden="true"><use href="#{name}"/></svg>'


def option(value, text):
    return f'<option value="{escape(value)}">{escape(text)}</option>'


def version_links(source, version):
    # Only update the stable release links and labels, never arbitrary version numbers in prose.
    return re.sub(r'(?<=/releases/download/v)' + VERSION + r'(?=/)|(?<=/releases/tag/v)' + VERSION +
                  r'(?=["\)])|(?<=/FrameCommander-)' + VERSION + r'(?=-)|(?<=data-version>v)' +
                  VERSION + r'(?=<)|(?<="softwareVersion": ")' + VERSION + r'(?=")|(?<=## Download )' +
                  VERSION + r'(?=\n)|(?<=## Скачать )' + VERSION + r'(?=\n)', version, source)


def render(lang, rows, automatic, version, site):
    ru = lang == 'ru'
    def t(en, rus):
        return rus if ru else en

    def info(row):
        return row[lang]

    def cat(row):
        return row['en']['category']

    def number(n):
        return f'{n:,}'.replace(',', '\u202f' if ru else ',')

    def title_key(row):
        return info(row)['name'].casefold()

    def plural(n, one, few, many):
        if 11 <= n % 100 <= 14:
            return many
        return one if n % 10 == 1 else few if 2 <= n % 10 <= 4 else many

    def count(n):
        return str(n) + ' ' + t('module' if n == 1 else 'modules', plural(n, 'модуль', 'модуля', 'модулей'))

    def ai_badge(row):
        # Older catalogs only marked README disclosures. Newer ones also cite Git authorship.
        sources = row.get('aiSources') or [{'source': 'readme'}]
        labels = {'readme': 'README', 'author': t('Commit author', 'Автор коммита'),
                  'coauthor': t('Co-author', 'Соавтор коммита')}
        repo = row['repo']
        tools = {}
        for entry in sources:
            kind = entry['source']
            path = '#readme' if kind == 'readme' else '/commit/' + entry['commit']
            text = labels[kind] + (t(' · artwork', ' · графика') if entry.get('artwork') else '')
            tools.setdefault(entry.get('tool'), {})[(path, kind)] = text
        named = [name for name in tools if name]
        label = t('AI-assisted', 'С помощью ИИ')
        if named:
            label = t('AI', 'ИИ') + ' · ' + escape(named[0])
            if all(link.get('artwork') for link in sources if link.get('tool') == named[0]):
                label += t(' (artwork)', ' (графика)')
            if len(named) > 1:
                label += f' +{len(named) - 1}'
        hint = t('AI tools and sources', 'Инструменты ИИ и источники')
        rows = []
        for tool, links in tools.items():
            fallback = t('Author disclosure', 'Сообщение автора') if named else t('Tool not specified', 'Инструмент не указан')
            caption = escape(tool) if tool else fallback
            refs = ''.join(f'<a href="https://github.com/{repo}{path}" class="aiSource" data-source="{kind}" target="_blank" '
                           f'rel="noopener noreferrer">{text}{icon("external")}</a>' for (path, kind), text in links.items())
            rows.append(f'<div class="aiLine"><bdi class="aiTool">{caption}</bdi>{refs}</div>')
        if row.get('aiFork'):
            note = t('This fork can include commits from its parent project.',
                     'В историю этого форка могут входить коммиты исходного проекта.')
            rows.append(f'<p class="aiFork">{note}</p>')
        return (f'<details class="aiInfo"><summary class="aiTag" title="{hint}">{label}</summary>'
                f'<div class="aiEvidence">{"".join(rows)}</div></details>')

    def archived(row):
        return t('Archived', 'В архиве') if row.get('archived') else ''

    categories = {}
    for row in rows:
        if categories.setdefault(cat(row), info(row)['category']) != info(row)['category']:
            raise ValueError(f'Inconsistent translations for {cat(row)}')
    cats = sorted(categories, key=lambda x: categories[x].casefold())
    for names in (cats, categories.values()):
        if len(set(map(slug, names))) != len(cats) or any(not slug(name) for name in names):
            raise ValueError('Ambiguous category links')
    counts = Counter(map(cat, rows))
    methods = {key: t(*values) for key, values in METHODS.items()}
    total = len(rows)
    available = sum(row['stage'] == 'released' for row in rows)
    planned = total - available
    preview = t('In development', 'В разработке')
    folder = t('', 'ru/')
    url = WEB + folder + 'modules/'
    article = t('MODULES.md', 'MODULES.ru.md')
    guide = t('README.md', 'README.ru.md')
    title = t('Steam Frame modules', 'Модули для Steam Frame')
    search = t('Search the catalog', 'Поиск по каталогу')
    assisted = sum(bool(row.get('aiAssisted')) for row in rows)
    ai_link = t(f'AI used in development ({assisted})', f'В разработке использован ИИ ({assisted})')
    summary = t(f'Frame Commander {version} includes all {total} projects in this directory.' if not planned else
                f'Frame Commander {version} lists {available} of these {total} projects.',
                f'В каталоге Frame Commander {version} — {count(available)}.' if not planned else
                f'В Frame Commander {version} доступно {available} из {total} ' + plural(total, 'проекта', 'проектов', 'проектов') + '.')
    if planned:
        summary += t(f' Projects marked **{preview}** are planned for a future catalog update ({planned}).',
                     f' Ещё {planned} ' + plural(planned, 'проект отмечен', 'проекта отмечены', 'проектов отмечены') +
                     f' как **{preview}**.')
    quick = t(f'Install {automatic} modules in two clicks.',
              f'В версии {version} можно установить {count(automatic)} в два клика.')
    changes = {}

    # Markdown directory and the links on both GitHub landing pages.
    heading = t('Categories', 'Категории')
    lines = [
        f'# {title}', '',
        f'[English](./MODULES.md) · [Русский](./MODULES.ru.md) · [Frame Commander](./{guide})', '',
        f'**[🔎 {search} ↗]({url})** · [{ai_link}]({url}?ai=used)', '',
        t('Find a name, author or feature on this page with **Ctrl+F** or **⌘F**. The website also filters by category, installation method and AI use.',
          'Для поиска по названию, автору или описанию на этой странице нажмите **Ctrl+F** или **⌘F**. На сайте можно выбрать категорию и способ установки, а также отфильтровать модули по использованию ИИ.'), '',
        summary, '',
        t('Installation in two clicks means selecting **Install** and confirming in Commander. Check the author’s GitHub page for prerequisites and updates.',
          'Установка в два клика означает, что достаточно нажать **Установить** и подтвердить выбор в Commander. Требования и обновления смотрите на GitHub у автора.'), '',
        '## ' + heading, '',
        ' · '.join(f'[{md(categories[c])} ({counts[c]})](#{slug(categories[c])})' for c in cats), '',
    ]
    for c in cats:
        lines.extend([f'## {md(categories[c])}', '',
                      t('| Module and GitHub | Description | Installation |', '| Модуль и GitHub | Описание | Установка |'),
                      '| --- | --- | --- |'])
        for row in sorted((m for m in rows if cat(m) == c), key=title_key):
            name, desc, repo = md(info(row)['name']), md(info(row)['summary']), row['repo']
            note = f' · {archived(row)}' if archived(row) else ''
            state = methods[row['method']]
            if row['stage'] == 'preview':
                state = f'**{preview}**<br>{state}'
            lines.append(f'| **{name}**<br>[{repo}](https://github.com/{repo}){note} | {desc} | {state} |')
        lines.extend(['', f'[↑ {heading}](#{slug(heading)}) · [{search}]({url}?category={slug(c)})', ''])
    changes[ROOT / '.github' / article] = '\n'.join(lines)
    guide_file = ROOT / '.github' / guide
    source = version_links(guide_file.read_text('utf-8'), version)
    link = t(f'{total} Steam Frame modules', f'{count(total)} для Steam Frame')
    intro = f'**[{link}](./{article})** · [{search}]({url}) · {quick}'
    source = region(source, 'intro', intro)
    changes[guide_file] = region(source, 'details', summary + ' ' + quick)
    if ru:
        manual = ROOT / 'README.md'
        text = f'{summary}\n\n{quick} Подключите гарнитуру, откройте **Модули → Автоустановка** и нажмите **Установить** рядом с нужным модулем. Проверьте источник и подтвердите установку.'
        changes[manual] = region(manual.read_text('utf-8'), 'details', text)

    home = site / folder / 'index.html'
    landing = version_links(home.read_text('utf-8'), version)
    hero = t(f'''      <h2>{total} modules for Steam Frame</h2>
      <p><strong>Install {automatic} in two clicks.</strong> In Commander, select Install and confirm. A short setup guide opens automatically.</p>
      <p>Find a VR keyboard, video player or monitoring tool. Search by author or feature and open the original GitHub repository.</p>
      <a class="guide" href="modules/"><span>Search all {total} modules</span> <svg><use href="#arrow"/></svg></a>''',
             f'''      <h2>{count(total)} для Steam Frame</h2>
      <p><strong>В два клика можно установить {count(automatic)}.</strong> В Commander нажмите «Установить» и подтвердите выбор. Затем откроется краткая инструкция.</p>
      <p>Найдите VR-клавиатуру, видеоплеер или датчик и откройте GitHub автора.</p>
      <a class="guide" href="modules/"><span>Открыть каталог и поиск</span> <svg><use href="#arrow"/></svg></a>''')
    landing = replace_one(landing, r'(?<=<div class="moduleCopy">)\s*<div class="kicker">.*?(?=\n    </div>)',
                          '\n      <div class="kicker">' + t('Community catalog','Каталог сообщества') + '</div>\n' + hero)
    # Metadata that describes the complete catalog and the released installer.
    landing = re.sub(r'Explore \d+ Steam Frame modules', f'Explore {total} Steam Frame modules', landing)
    landing = re.sub(r'каталог из \d+ (?:модуля|модулей) для Steam Frame',
                     f'каталог из {total} ' + plural(total, 'модуля', 'модулей', 'модулей') + ' для Steam Frame', landing)
    landing = replace_one(landing, r'"(?:Search \d+ Steam Frame community projects|Поиск по \d+ (?:проекту|проектам) для Steam Frame)"',
                          t(f'"Search {total} Steam Frame community projects"', f'"Поиск по {total} ' + plural(total, 'проекту', 'проектам', 'проектам') + ' для Steam Frame"'))
    changes[home] = replace_one(landing, r'"(?:Two-click installation for \d+ modules|Установка \d+ (?:модуля|модулей) в два клика)"',
                                t(f'"Two-click installation for {automatic} modules"', f'"Установка {automatic} ' + plural(automatic, 'модуля', 'модулей', 'модулей') + ' в два клика"'))

    # Keep header, footer, search UI, artwork and icons owned by the website.
    page_file = site / folder / 'modules/index.html'
    page = page_file.read_text('utf-8')
    page = re.sub(r'Browse \d+ community projects', f'Browse {total} community projects', page)
    page = re.sub(r'В каталоге \d+ (?:проект|проекта|проектов) сообщества',
                  f'В каталоге {total} ' + plural(total, 'проект', 'проекта', 'проектов') + ' сообщества', page)
    options = option('', t('All categories','Все категории')) + ''.join(option(slug(c), categories[c]) for c in cats)
    page = replace_one(page, r'<select id="category"[^>]*>.*?</select>',
                       f'<select id="category" aria-label="{t("Category","Категория")}">{options}</select>')
    page = replace_one(page, r'<b id="matches">\d+</b> (of|из) \d+', f'<b id="matches">{total}</b> {t("of","из")} {total}')
    entries = []
    for row in sorted(rows, key=lambda x: (-x['stars'], title_key(x))):
        repo = row['repo']
        name, desc = escape(info(row)['name']), escape(info(row)['summary'])
        more = row[t('ru','en')]
        tag = slug(cat(row))
        symbol = tag if f'<symbol id="{tag}"' in page else 'apps'
        extras = escape(' '.join((more['name'], more['summary'], more['category'])))
        status, stage = row['method'], row['stage']
        badge = f'<small class="preview">{preview}</small>' if stage == 'preview' else ''
        note = f'<small class="archived">{archived(row)}</small>' if archived(row) else ''
        ai = 'used' if row.get('aiAssisted') is True else 'unknown'
        if ai == 'used':
            note += ai_badge(row)
        star_label, load_label = t('GitHub stars','Звёзды GitHub'), t('Downloads','Загрузки')
        stars = number(row['stars'])
        dl = ('≈' if row.get('approximate') else '') + number(row['downloads'])
        entries.append(f'''    <li data-cat="{tag}" data-method="{status}" data-ai="{ai}" data-stars="{row['stars']}" data-loads="{row['downloads']}" data-alias="{extras}">
      <div class="tile">{icon(symbol)}</div>
      <div class="about"><div class="heading"><h2>{name}</h2><span class="category">{escape(info(row)['category'])}</span>{badge}{note}</div>
        <p>{desc}</p>
        <a class="source" href="https://github.com/{repo}" target="_blank" rel="noopener noreferrer">{icon('github')}{repo}{icon('external')}</a>
      </div>
      <span class="method {status}">{methods[status]}</span>
      <div class="numbers"><span title="{star_label}">{icon('star')}<span class="visuallyHidden">{star_label} </span>{stars}</span><span title="{load_label}">{icon('downloadIcon')}<span class="visuallyHidden">{load_label} </span>{dl}</span></div>
    </li>''')
    changes[page_file] = replace_one(page, r'<ul id="results"[^>]*>.*?</ul>',
                                     f'<ul id="results" aria-label="{title}">\n' + '\n'.join(entries) + '\n  </ul>')
    return changes


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--site', required=True, type=Path, help='Checkout of the gh-pages branch')
    parser.add_argument('--release', required=True, help='Stable release tag, e.g. v0.6.5')
    parser.add_argument('--check', action='store_true', help='Report outdated files without writing')
    args = parser.parse_args()
    site = args.site.resolve()
    rows, automatic, files = load_data(args.release)
    for lang in ('en', 'ru'):
        files.update(render(lang, rows, automatic, args.release[1:], site))
    print(f'{len(rows)} projects, {sum(m["stage"]=="released" for m in rows)} in {args.release}, {automatic} automatic installs')
    changed = False
    for path, data in files.items():
        if path.resolve() != path:
            raise ValueError(f'Unexpected symlink: {path}')
        text = data.rstrip() + '\n'
        if path.read_text('utf-8') != text:
            print(f'Update {path.relative_to(ROOT if path.is_relative_to(ROOT) else site)}')
            changed = True
            if not args.check:
                path.write_bytes(text.encode('utf-8'))
    if args.check and changed:
        raise SystemExit(1)


if __name__ == '__main__':
    main()
