"""Only needed to regenerate the synthetic fixtures. Tests run offline using .NET alone."""
from datetime import datetime
from io import BytesIO
from pathlib import Path

from docx import Document
from docx.oxml import OxmlElement
from docx.oxml.ns import qn
from docx.opc.constants import RELATIONSHIP_TYPE
from openpyxl import Workbook
from PIL import Image
import xlsxwriter

samples = Path(__file__).resolve().parent / 'Samples'
samples.mkdir(exist_ok=True)

book = Workbook()
sheet = book.active
sheet.title = '技能'
sheet.append(['编号', '测试', '名称', '几率', '上线时间', '公式'])
sheet.append([10, '仅限内部列', '疾风', 0.15, datetime(2024, 2, 29), '=1+1'])
sheet['A2'].number_format = '00000'
sheet['D2'].number_format = '0.0%'
sheet['E2'].number_format = 'yyyy-mm-dd'
sheet.column_dimensions['B'].hidden = True
sheet['A3'] = '仅限内部行'
sheet.row_dimensions[3].hidden = True
for state in ['hidden', 'veryHidden']:
    hidden = book.create_sheet('仅限内部表' + state)
    hidden.sheet_state = state
    hidden['A1'] = '仅限内部表正文'
second = book.create_sheet('怪物')
second['AA821'] = '山谷精灵'
book.save(samples / 'skills.xlsx')

with xlsxwriter.Workbook(samples / 'cache.xlsx') as workbook:
    ws = workbook.add_worksheet('预算')
    ws.write_string(0, 0, '共享字符串')
    ws.write_formula(2, 0, '=100+23.45', workbook.add_format({'num_format': '0.00'}), 123.45)
    ws.write_comment(2, 0, '仅限内部表格批注')
    ws.write_number(3, 0, 5.6, workbook.add_format({'num_format': '0.00 "USD"'}))
    ws.write_number(4, 0, 0.5, workbook.add_format({'num_format': 'hh:mm'}))

doc = Document()
doc.add_heading('技能手册', 1)
p = doc.add_paragraph()
p.add_run('粗体').bold = True
p.add_run('斜体').italic = True
p.add_run('作废').font.strike = True
p.add_run('仅限内部隐藏文字').font.hidden = True
doc.add_comment(p.runs[0], '仅限内部批注', author='测试')
deleted = OxmlElement('w:del')
r = OxmlElement('w:r')
t = OxmlElement('w:delText')
t.text = '仅限内部修订'
r.append(t)
deleted.append(r)
p._p.append(deleted)
doc.add_paragraph('被动效果', style='List Bullet')
doc.add_paragraph('战斗流程', style='List Number')
doc.add_heading('角色成长', 2)
doc.add_paragraph('SKILL_1024 增长值')
table = doc.add_table(2, 2)
table.cell(0, 0).text = '职业'
table.cell(0, 1).text = '法力'
table.cell(1, 0).text = '见习术士'
table.cell(1, 1).text = '123'
image = BytesIO()
Image.new('RGB', (8, 8), '#328AB3').save(image, 'PNG')
doc.add_picture(image)
for label, url in [('品牌资料', 'https://example.org/manual'), ('本地地址', 'file:///test.txt')]:
    p = doc.add_paragraph()
    target = p.part.relate_to(url, RELATIONSHIP_TYPE.HYPERLINK, is_external=True)
    h = OxmlElement('w:hyperlink')
    h.set(qn('r:id'), target)
    link_run = p.add_run(label)
    h.append(link_run._r)
    p._p.append(h)
doc.add_paragraph('![文字](https://example.org/blocked.png)')
doc.save(samples / 'guide.docx')
