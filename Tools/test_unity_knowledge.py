from contextlib import closing
import io
import os
from pathlib import Path
import sys
import tempfile
import unittest
import zipfile
import importlib.util
from unittest.mock import patch

from unity_knowledge import document_sections, install, source_fields

BACKEND = os.environ.get('SAKURA_KNOWLEDGE_TEST_BACKEND')


def office_zip(parts):
    buffer = io.BytesIO()
    with zipfile.ZipFile(buffer, 'w', zipfile.ZIP_DEFLATED) as archive:
        for name, content in parts.items():
            archive.writestr(name, content)
    return buffer.getvalue()


class UnityKnowledgeTests(unittest.TestCase):
    def test_docx_preserves_heading_and_table_text(self):
        content = office_zip({'word/document.xml': '''<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>
          <w:p><w:r><w:t>Opening</w:t></w:r></w:p>
          <w:p><w:pPr><w:pStyle w:val="Heading1"/></w:pPr><w:r><w:t>Budget</w:t></w:r></w:p>
          <w:tbl><w:tr><w:tc><w:p><w:r><w:t>Allocation</w:t></w:r></w:p></w:tc></w:tr></w:tbl>
          </w:body></w:document>'''})
        self.assertEqual(list(document_sections('.docx', content)), [
            ('Opening text', 'Opening'), ('Budget', 'Budget\nAllocation'),
        ])

    def test_powerpoint_uses_presentation_order_instead_of_member_names(self):
        drawing = 'http://schemas.openxmlformats.org/drawingml/2006/main'
        office = 'http://schemas.openxmlformats.org/officeDocument/2006/relationships'
        content = office_zip({
            'ppt/presentation.xml': f'''<p:presentation xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main" xmlns:r="{office}">
              <p:sldIdLst><p:sldId r:id="rId2"/><p:sldId r:id="rId1"/></p:sldIdLst></p:presentation>''',
            'ppt/_rels/presentation.xml.rels': f'''<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Target="slides/slide1.xml" Type="{office}/slide"/>
              <Relationship Id="rId2" Target="slides/slide2.xml" Type="{office}/slide"/></Relationships>''',
            'ppt/slides/slide1.xml': f'<slide xmlns:a="{drawing}"><a:p><a:r><a:t>Second</a:t></a:r></a:p></slide>',
            'ppt/slides/slide2.xml': f'<slide xmlns:a="{drawing}"><a:p><a:r><a:t>First</a:t></a:r></a:p></slide>',
        })
        self.assertEqual(list(document_sections('.pptx', content)), [('Slide 1', 'First'), ('Slide 2', 'Second')])

    @unittest.skipUnless(importlib.util.find_spec('openpyxl'), 'OpenPyXL is included in the Windows backend')
    def test_workbook_keeps_sheet_name_and_row_numbers(self):
        from openpyxl import Workbook
        workbook = Workbook()
        try:
            sheet = workbook.active
            sheet.title = 'Budget'
            sheet['A3'] = 'Spending'
            sheet['B3'] = 200
            buffer = io.BytesIO()
            workbook.save(buffer)
        finally:
            workbook.close()
        self.assertEqual(list(document_sections('.xlsx', buffer.getvalue())), [('Sheet Budget', 'Row 3: Spending | 200')])

    @unittest.skipUnless(importlib.util.find_spec('pypdf'), 'pypdf is included in the Windows backend')
    def test_pdf_retains_page_number_after_empty_page(self):
        from pypdf import PdfWriter
        from pypdf.generic import DecodedStreamObject, DictionaryObject, NameObject
        writer = PdfWriter()
        writer.add_blank_page(500, 500)
        page = writer.add_blank_page(500, 500)
        page[NameObject('/Resources')] = DictionaryObject({NameObject('/Font'): DictionaryObject({
            NameObject('/F1'): DictionaryObject({NameObject('/Type'): NameObject('/Font'),
                                                  NameObject('/Subtype'): NameObject('/Type1'),
                                                  NameObject('/BaseFont'): NameObject('/Helvetica')}),
        })})
        stream = DecodedStreamObject()
        stream.set_data(b'BT /F1 12 Tf 10 50 Td (Second page text) Tj ET')
        page.replace_contents(stream)
        buffer = io.BytesIO()
        writer.write(buffer)
        self.assertEqual(list(document_sections('.pdf', buffer.getvalue())), [('Page 2', 'Second page text')])

    def test_search_result_exposes_original_source_and_locator(self):
        row = {'source': 'reports/monthly.pdf\x1f2\x1fPage 7', 'folder': 'C:/Research', 'text': 'Monthly spend'}
        self.assertEqual(source_fields(row), {
            **row, 'source': 'reports/monthly.pdf', 'section': 'Page 7',
        })

    def test_invalid_office_archive_has_readable_error(self):
        with self.assertRaisesRegex(ValueError, 'could not be read'):
            list(document_sections('.docx', b'not an Office document'))

    @unittest.skipUnless(BACKEND, 'Set SAKURA_KNOWLEDGE_TEST_BACKEND for the real backend integration test')
    def test_full_folder_index_can_replace_a_source_that_was_renamed(self):
        sys.path.insert(0, BACKEND)
        try:
            import knowledge_folders as backend
            from agent_knowledge import Knowledge
            install()
            with tempfile.TemporaryDirectory() as directory:
                root = Path(directory).resolve()
                documents = root / 'Reports'
                documents.mkdir()
                previous = documents / 'draft.txt'
                previous.write_text('marmalade budget', encoding='utf-8')
                index = Knowledge(root / 'index.sqlite3')
                folders = backend.FolderKnowledge(root / 'folders.json', index)
                folders.index(backend.manifest(documents))
                with closing(index.connect()) as db, db:
                    db.executemany('INSERT INTO sources VALUES (?, ?, ?)',
                                   [('other approved folder', str(i), '') for i in range(1999)])
                previous.rename(documents / 'final.txt')
                reviewed = backend.manifest(documents)
                with patch.object(index, 'index', side_effect=ValueError('Write failed')):
                    with self.assertRaisesRegex(ValueError, 'Write failed'):
                        folders.index(reviewed)
                self.assertEqual(['draft.txt'], [row['source'] for row in folders.search('marmalade')['results']])
                self.assertEqual(1, folders.index(reviewed)['indexed'])
                self.assertEqual(['final.txt'], [row['source'] for row in folders.search('marmalade')['results']])
        finally:
            sys.path.remove(BACKEND)

    @unittest.skipUnless(BACKEND, 'Set SAKURA_KNOWLEDGE_TEST_BACKEND for the real backend integration test')
    def test_approved_folder_indexes_document_sections_and_retires_stale_sources(self):
        sys.path.insert(0, BACKEND)
        try:
            import knowledge_folders as backend
            from agent_knowledge import Knowledge
            install()
            with tempfile.TemporaryDirectory() as directory:
                root = Path(directory).resolve()
                documents = root / 'Reports'
                documents.mkdir()
                document = documents / 'Budget.docx'
                document.write_bytes(office_zip({'word/document.xml': '''<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
                  <w:p><w:pPr><w:pStyle w:val="Heading1"/></w:pPr><w:r><w:t>Overview</w:t></w:r></w:p>
                  <w:p><w:r><w:t>marmalade</w:t></w:r></w:p></w:document>'''}))
                folders = backend.FolderKnowledge(root / 'folders.json', Knowledge(root / 'index.sqlite3'))
                reviewed = backend.manifest(documents)
                self.assertEqual([row['path'] for row in reviewed['files']], ['Budget.docx'])
                self.assertEqual(folders.index(reviewed)['indexed'], 1)
                result = folders.search('marmalade')['results'][0]
                self.assertEqual((result['folder'], result['source'], result['section']),
                                 (str(documents), 'Budget.docx', 'Overview'))
                document.write_bytes(b'changed Office file')
                with self.assertRaisesRegex(ValueError, 'changed after review'):
                    folders.index(reviewed)
                self.assertEqual(folders.index(backend.manifest(documents))['skipped'][0]['source'], 'Budget.docx')
                self.assertFalse(folders.search('marmalade')['results'])
                self.assertTrue(document.exists())
        finally:
            sys.path.remove(BACKEND)


if __name__ == '__main__':
    unittest.main()
