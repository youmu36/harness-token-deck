"""Check the active workspace without traversing archived builds or local test runs."""
import ast
import re
from pathlib import Path
from urllib.parse import unquote

ROOT = Path(__file__).resolve().parents[1]
HEADING = re.compile(r'^#{1,6}\s+(.+?)\s*#*$', re.M)
LINK = re.compile(r'!?\[[^\]\n]*\]\(([^\s)]+)\)')


def slug(title):
    return re.sub(r'[^\w -]', '', title.lower()).replace(' ', '-')


def main():
    pages = [*ROOT.glob('*.md'), *sorted((ROOT / 'docs').rglob('*.md'))]
    texts = {p: p.read_text(encoding='utf-8-sig') for p in pages}
    anchors = {p: {slug(h) for h in HEADING.findall(text)} for p, text in texts.items()}
    public = {p.resolve() for p in pages if p.parent == ROOT or
              p == ROOT / 'docs/README.md' or p.parent == ROOT / 'docs/guide'}
    errors = []
    links = 0
    for page, text in texts.items():
        for ref in LINK.findall(text):
            if '://' in ref or ref.startswith('mailto:'):
                continue
            file, _, tag = ref.partition('#')
            dest = (page.parent / unquote(file)).resolve() if file else page
            links += 1
            label = f'{page.relative_to(ROOT)} => {ref}'
            if not dest.is_relative_to(ROOT) or dest.is_relative_to(ROOT / '待手动清理'):
                errors.append(f'{label}: outside active workspace')
            elif page.resolve() in public and dest.is_relative_to(ROOT / 'docs') and dest not in public:
                errors.append(f'{label}: public page links to private documentation')
            elif not dest.exists():
                errors.append(f'{label}: missing target')
            elif tag and dest.suffix.lower() == '.md' and unquote(tag) not in anchors.get(dest, set()):
                errors.append(f'{label}: missing anchor')

    for pattern in ('src/**/*.cs', 'tests/**/*.cs', 'tools/*.py', 'tools/*.ps1',
                    'tools/*.cjs', 'tools/installer/*.nsi', 'src/**/*.vue',
                    'src/**/*.ts', 'src/Desktop/Receipts/*.js', 'src/**/*.css', 'src/**/*.html'):
        for path in ROOT.glob(pattern):
            if {'obj', 'bin', 'node_modules', 'dist'}.intersection(path.parts) or not path.is_file():
                continue
            texts[path] = path.read_text(encoding='utf-8-sig')
    for path, text in texts.items():
        if path == ROOT / 'docs/Archive/rebuild plan.md':
            continue  # Keep the original proposal verbatim.
        if any(line.endswith((' ', '\t')) for line in text.splitlines()):
            errors.append(f'{path.relative_to(ROOT)}: trailing whitespace')
        if path.suffix == '.py':
            ast.parse(text, filename=str(path))
    if errors:
        raise SystemExit('\n'.join(errors))
    print(f'{len(pages)} Markdown files / {links} local targets and anchors; whitespace and Python syntax OK')


if __name__ == '__main__':
    main()
