"""Office and PDF sections for the existing approved local knowledge folders."""

from contextlib import closing
import hashlib
import io
from itertools import islice
import json
from pathlib import Path
import posixpath
import re
import stat
from xml.etree import ElementTree
import zipfile


DOCUMENTS = {'.docx', '.pdf', '.pptx', '.xlsx'}
MAX_CHARACTERS = 1_000_000
MAX_SECTIONS = 150
SECTION_SEPARATOR = '\x1f'
WORD = '{http://schemas.openxmlformats.org/wordprocessingml/2006/main}'
DRAWING = '{http://schemas.openxmlformats.org/drawingml/2006/main}'
PRESENTATION = '{http://schemas.openxmlformats.org/presentationml/2006/main}'
RELATION = '{http://schemas.openxmlformats.org/officeDocument/2006/relationships}'


def paragraph_text(paragraph, namespace):
    return ''.join(node.text or '' for node in paragraph.iter(namespace + 't')).strip()


def word_sections(archive):
    root = ElementTree.fromstring(archive.read('word/document.xml'))
    title = 'Opening text'
    paragraphs = []
    for paragraph in root.iter(WORD + 'p'):
        text = paragraph_text(paragraph, WORD)
        if not text:
            continue
        style = paragraph.find(f'{WORD}pPr/{WORD}pStyle')
        outline = paragraph.find(f'{WORD}pPr/{WORD}outlineLvl')
        if outline is not None or (style is not None and re.fullmatch(r'heading[1-9]', style.get(WORD + 'val', ''), re.I)):
            if paragraphs:
                yield title, '\n'.join(paragraphs)
            title = text
            paragraphs = []
        paragraphs.append(text)
    if paragraphs:
        yield title, '\n'.join(paragraphs)


def slide_sections(archive):
    presentation = ElementTree.fromstring(archive.read('ppt/presentation.xml'))
    relations = ElementTree.fromstring(archive.read('ppt/_rels/presentation.xml.rels'))
    targets = {entry.get('Id'): entry.get('Target', '') for entry in relations
               if entry.get('TargetMode') != 'External' and entry.get('Type', '').endswith('/slide')}
    for number, slide in enumerate(presentation.findall(f'{PRESENTATION}sldIdLst/{PRESENTATION}sldId'), 1):
        target = targets.get(slide.get(RELATION + 'id'))
        if not target:
            continue
        member = posixpath.normpath(target.lstrip('/') if target.startswith('/') else posixpath.join('ppt', target))
        if not member.startswith('ppt/slides/') or not member.endswith('.xml'):
            continue
        root = ElementTree.fromstring(archive.read(member))
        yield f'Slide {number}', '\n'.join(paragraph_text(node, DRAWING) for node in root.iter(DRAWING + 'p'))


def sheet_sections(data):
    from openpyxl import load_workbook

    with closing(load_workbook(io.BytesIO(data), read_only=True, data_only=True, keep_links=False)) as book:
        for sheet in book.worksheets:
            lines = []
            length = 0
            for number, row in enumerate(sheet.iter_rows(max_row=min(sheet.max_row or 2000, 2000),
                                                         max_col=min(sheet.max_column or 100, 100), values_only=True), 1):
                cells = [str(value)[:2000] if value is not None else '' for value in row]
                if not any(cells):
                    continue
                line = f'Row {number}: ' + ' | '.join(cells).rstrip(' |')
                lines.append(line)
                length += len(line) + 1
                if length >= MAX_CHARACTERS:
                    break
            yield f'Sheet {sheet.title}', '\n'.join(lines)


def pdf_sections(data):
    from pypdf import PdfReader

    with closing(PdfReader(io.BytesIO(data))) as reader:
        if reader.is_encrypted and not reader.decrypt(''):
            raise ValueError('Unlock the PDF before indexing it.')
        for number, page in enumerate(islice(reader.pages, MAX_SECTIONS), 1):
            yield f'Page {number}', page.extract_text() or ''


def document_sections(extension, data):
    """Read local content only and keep each section attached to its original locator."""
    if extension not in DOCUMENTS:
        raise ValueError('Choose a DOCX, PDF, PPTX or XLSX file.')
    try:
        if extension == '.pdf':
            sections = pdf_sections(data)
        else:
            with zipfile.ZipFile(io.BytesIO(data)) as archive:
                entries = archive.infolist()
                if len(entries) > 5000 or sum(entry.file_size for entry in entries) > 32 * 1024 * 1024:
                    raise ValueError('The Office document expands beyond the supported size.')
                if extension == '.xlsx':
                    sections = sheet_sections(data)
                else:
                    sections = word_sections(archive) if extension == '.docx' else slide_sections(archive)
                    yield from bounded_sections(sections)
                    return
        yield from bounded_sections(sections)
    except ValueError:
        raise
    except ImportError as error:
        raise ValueError(f'The local {extension[1:].upper()} reader is unavailable.') from error
    except Exception as error:
        raise ValueError(f'The {extension[1:].upper()} file could not be read.') from error


def bounded_sections(sections):
    remaining = MAX_CHARACTERS
    with closing(sections):
        for title, text in islice(sections, MAX_SECTIONS):
            text = text[:remaining].strip()
            if text:
                yield ' '.join(title.split())[:140], text
                remaining -= len(text)
            if remaining <= 0:
                break


def source_fields(row):
    parts = row['source'].split(SECTION_SEPARATOR, 2)
    if len(parts) == 3:
        return {**row, 'source': parts[0], 'section': parts[2]}
    return row


def install():
    """Wire into both the existing approval route and the Agent's folder tool."""
    from agent_history import redact_text
    import knowledge_folders as backend

    class DocumentFolderKnowledge(backend.FolderKnowledge):
        def index(self, reviewed, semantic=False):
            current = backend.manifest(reviewed['root'])
            if current != reviewed:
                raise ValueError('Folder changed after review. Review it again.')
            root = Path(current['root'])
            entries, skipped = [], []
            characters = 0
            for row in current['files']:
                relative = row['path']
                path = root / relative
                info = path.lstat()
                if (stat.S_ISLNK(info.st_mode) or getattr(info, 'st_file_attributes', 0) &
                        stat.FILE_ATTRIBUTE_REPARSE_POINT or path.resolve() != path):
                    raise ValueError('A file became a link. Review again.')
                with path.open('rb') as handle:
                    data = handle.read(row['bytes'] + 1)
                if len(data) != row['bytes'] or hashlib.sha256(data).hexdigest() != row['sha256']:
                    raise ValueError('File changed during indexing. Review again.')

                extension = path.suffix.casefold()
                try:
                    if SECTION_SEPARATOR in relative or len(relative) > 400:
                        raise ValueError('The file path is too long or contains unsupported characters.')
                    if extension in DOCUMENTS:
                        if len(relative) > 390:
                            raise ValueError('The document path is too long for its section citation.')
                        sections = list(document_sections(extension, data))
                        sources = []
                        for number, (title, text) in enumerate(sections, 1):
                            source = f'{relative}{SECTION_SEPARATOR}{number}{SECTION_SEPARATOR}'
                            sources.append((source + redact_text(title)[:400 - len(source)], text))
                    else:
                        text = data.decode('utf-8-sig')
                        sources = [(relative, text)] if text.strip() else []
                    if not sources:
                        raise ValueError('No readable text was found.')
                except UnicodeDecodeError:
                    skipped.append({'source': relative, 'reason': 'Expected UTF-8 text.'})
                    continue
                except ValueError as error:
                    skipped.append({'source': relative, 'reason': str(error)[:200]})
                    continue
                characters += sum(len(text) for _, text in sources)
                if characters > 10_000_000:
                    raise ValueError('Choose a smaller folder (limit 10 million extracted characters).')
                entries.append((relative, sources))

            indexed = []
            keep = {source for _, sources in entries for source, _ in sources}
            with backend.state_lock(self.path):
                items = [row for row in self.folders() if row['root'] != str(root)]
                if len(items) >= 20:
                    raise ValueError('Folder library is full (20). Remove an old folder first.')
                with closing(self.knowledge.connect()) as db, db:
                    db.execute('BEGIN IMMEDIATE')
                    previous = {row[0] for row in db.execute('SELECT source FROM sources WHERE workspace=?', (str(root),))}
                    total = db.execute('SELECT count(*) FROM sources').fetchone()[0]
                    if total - len(previous) + len(keep) > 2000:
                        raise ValueError('The local evidence index is full. Remove old folders or index a smaller folder.')
                    for source in previous - keep:
                        for table in ('chunks', 'semantic_chunks', 'sources'):
                            db.execute('DELETE FROM ' + table + ' WHERE workspace=? AND source=?', (str(root), source))
                    for relative, sources in entries:
                        for source, text in sources:
                            self.knowledge.index(root, source, text, transaction=db)
                        indexed.append({'source': relative, 'sections': len(sources)})

                revision = hashlib.sha256(json.dumps(current, sort_keys=True).encode()).hexdigest()
                items.append({'root': str(root), 'identity': current['identity'], 'files': len(indexed),
                              'semantic_requested': semantic, 'revision': revision})
                backend.atomic_text(self.path, json.dumps(items))
                if semantic:
                    for source in keep:
                        self.knowledge.embed_source(root, source)
            return {'ok': True, 'folder': str(root), 'indexed': len(indexed), 'results': indexed, 'skipped': skipped}

        def search(self, query):
            response = super().search(query)
            response['results'] = [source_fields(row) for row in response['results']]
            return response

    backend.TEXT.update(DOCUMENTS)
    backend.FolderKnowledge = DocumentFolderKnowledge
