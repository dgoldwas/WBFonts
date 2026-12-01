"""Build the seven-page WBFonts sales sheet from the README screenshots, in the style of WBDAW's sales sheet.

Run tools/make-screenshots.ps1 first if the interface has changed, then: python docs/sales/build_sales_sheet.py
"""
from pathlib import Path
import math
from PIL import Image, ImageOps
from reportlab.pdfgen import canvas
from reportlab.pdfbase import pdfmetrics
from reportlab.pdfbase.ttfonts import TTFont
from reportlab.lib.colors import HexColor
from reportlab.lib.utils import ImageReader
import pymupdf

ROOT = Path(__file__).resolve().parents[2]
OUT = Path(__file__).resolve().parent
QA = OUT / 'preview'
QA.mkdir(exist_ok=True)
for name, file in [('Regular', 'segoeui.ttf'), ('Bold', 'segoeuib.ttf'), ('Light', 'segoeuil.ttf')]:
    pdfmetrics.registerFont(TTFont(name, str(Path('C:/Windows/Fonts') / file)))
W, H = 1000, 700
# Warm Butter suite palette.
DARK = '#0D0F13'; PAPER = '#F3F2EC'; WHITE = '#F2F4F8'; INK = '#14161A'; MUTED = '#A6AEBD'
BUTTER = '#F5C451'; PANEL = '#1A1C21'; GROUP = '#15171C'; RULE = '#2A2E36'; FRAME = '#4C525D'
ICON = ROOT / 'src/WBFonts.App/Assets/WBFonts-icon.png'
SHOTS = {k: ROOT / 'docs/screenshots' / f'{k}.png'
         for k in ['hero', 'families', 'family', 'similar', 'google', 'light', 'glyphs', 'settings']}
NAMES = ['Libraries & Sets', 'Families', 'Find Similar', 'Google & Adobe', 'Glyphs']
REPO_URL = 'https://github.com/dgoldwas/WBFonts'
PAGE_COUNT = 7
PDF_PATH = OUT / 'WBFonts-Sales-Sheet.pdf'
pdf = canvas.Canvas(str(PDF_PATH), pagesize=(W, H), pageCompression=1)
pdf.setTitle('WBFonts | Every font you own, switched on only when you need it')
pdf.setAuthor('Warm Butter Design')
pdf.setSubject('Seven-page product sales sheet: overview, five features and feature summary')


def rect(x, y, w, h, color, r=0):
    pdf.setFillColor(HexColor(color))
    if r: pdf.roundRect(x, H - y - h, w, h, r, fill=1, stroke=0)
    else: pdf.rect(x, H - y - h, w, h, fill=1, stroke=0)


def line(x, y, x2, y2, color, width=.7):
    pdf.setStrokeColor(HexColor(color)); pdf.setLineWidth(width)
    pdf.line(x, H - y, x2, H - y2)


def text(s, x, y, size=12, color=WHITE, font='Regular'):
    pdf.setFont(font, size); pdf.setFillColor(HexColor(color)); pdf.drawString(x, H - y - size, s)


def badge(label, x, y, diameter, accent):
    rect(x, y, diameter, diameter, accent, diameter / 2)
    pdf.setFont('Bold', 9); pdf.setFillColor(HexColor(INK))
    # Digits sit on the baseline with a cap height of about 0.7 em: centre that box in the circle.
    pdf.drawCentredString(x + diameter / 2, H - y - diameter / 2 - 9 * .35, label)


def para(s, x, y, w, size=12, color=WHITE, font='Regular', leading=None):
    leading = leading or size * 1.5
    rows = []; row = ''
    for word in s.split():
        test = (row + ' ' + word).strip()
        if pdfmetrics.stringWidth(test, font, size) > w and row: rows.append(row); row = word
        else: row = test
    if row: rows.append(row)
    for i, row in enumerate(rows): text(row, x, y + i * leading, size, color, font)
    return y + len(rows) * leading


def shot(key, x, y, w, shadow=True, maxh=None):
    im = Image.open(SHOTS[key]).convert('RGB'); h = w * im.height / im.width
    if maxh and h > maxh:
        neww = w * maxh / h
        x += (w - neww) / 2
        w, h = neww, maxh
    if shadow: rect(x + 5, y + 7, w, h, '#050608', 5)
    rect(x - 1, y - 1, w + 2, h + 2, FRAME, 3)
    pdf.drawImage(ImageReader(im), x, H - y - h, width=w, height=h)
    return x, h


def header(label, light=False):
    fg = INK if light else WHITE; dim = '#596568' if light else MUTED
    pdf.drawImage(str(ICON), 40, H - 62, width=30, height=30, mask='auto')
    text('WBFonts', 75, 30, 22, fg, 'Bold')
    text('THE FONT MANAGER FOR WINDOWS', 75 + pdfmetrics.stringWidth('WBFonts', 'Bold', 22) + 26, 40, 8.6, dim, 'Bold')
    tw = pdfmetrics.stringWidth(label, 'Bold', 9)
    text(label, W - 44 - tw, 40, 9, dim, 'Bold')
    line(44, 75, 956, 75, '#CDD2CC' if light else RULE)


def footer(page, label, light=False):
    fg = '#596568' if light else MUTED
    line(44, 662, 956, 662, '#CDD2CC' if light else RULE)
    text('WBFONTS  /  PRODUCT OVERVIEW', 44, 676, 8, fg, 'Bold')
    text(label, 391, 676, 8, fg)
    text(f'{page:02d} / {PAGE_COUNT:02d}', 914, 675, 9, fg, 'Bold')


def backdrop():
    rect(0, 0, W, H, DARK)
    pdf.saveState()
    pdf.radialGradient(120, H + 40, 620, [HexColor('#2A2418'), HexColor(DARK)], extend=False)
    pdf.restoreState()
    pdf.saveState()
    pdf.radialGradient(W - 60, -60, 560, [HexColor('#171B24'), HexColor(DARK)], extend=False)
    pdf.restoreState()


def specimen(x, y, w, h):
    """A faint type specimen behind the cover shots: the font-manager counterpart of WBDAW's waveform."""
    rect(x, y, w, h, GROUP)
    pdf.saveState()
    p = pdf.beginPath(); p.rect(x, H - y - h, w, h); pdf.clipPath(p, stroke=0, fill=0)
    rows = [('Aa', 'Light', 150), ('Gg', 'Bold', 150), ('Qq', 'Light', 150), ('&', 'Bold', 150)]
    for i, (s, font, size) in enumerate(rows):
        text(s, x + 6, y + 4 + i * 112, size, '#22252C', font)
    pdf.restoreState()


# ---- 1. Cover --------------------------------------------------------------------------------------------------
backdrop()
specimen(810, 76, 190, 474)
header('ONE LIBRARY. EVERY FONT YOU OWN.')
text('LIBRARIES  /  SETS  /  GOOGLE FONTS  /  ADOBE FONTS', 44, 104, 9, BUTTER, 'Bold')
text('Every font.', 44, 143, 49, WHITE, 'Light')
text('One place.', 44, 199, 49, WHITE, 'Bold')
text('On when', 44, 266, 49, WHITE, 'Light')
text('you need it.', 44, 322, 49, BUTTER, 'Bold')
para('Browse everything you own with live previews. Activate only the fonts the job needs.', 44, 406, 345, 16, WHITE, leading=24)
para('A Windows font manager for designers, studios and anyone moving off Monotype Connect, Extensis or Suitcase Fusion.',
     44, 497, 340, 11.5, MUTED)
shot('hero', 431, 130, 520, maxh=320)
shot('light', 566, 329, 370, maxh=210)
text('THE REAL APP. DARK OR LIGHT, SEVEN ACCENTS.', 435, 555, 8.5, MUTED, 'Bold')
for i, name in enumerate(NAMES):
    x = 44 + i * 185
    rect(x, 585, 173, 59, PANEL, 4)
    text(f'0{i + 1}', x + 12, 592, 9, BUTTER, 'Bold')
    text(name, x + 12, 611, 12, WHITE, 'Bold')
    line(x + 12, 639, x + 159, 639, BUTTER if i == 0 else FRAME, 1.5)
footer(1, 'One library. Five ways to find the right font.')
pdf.showPage()


def section(page, key, index, title, headline, sub, features, caption, ribbon, verb):
    backdrop()
    header(f'0{index + 1}  /  {title.upper()}')
    text(f'0{index + 1}', 874, 92, 71, '#24272E', 'Light')
    text(title.upper(), 44, 99, 10, BUTTER, 'Bold')
    text(headline, 44, 122, 39, WHITE, 'Bold')
    para(sub, 44, 179, 802, 13, MUTED, leading=19)
    sx, _ = shot(key, 44, 234, 666, maxh=366)
    text(caption, sx, 613, 9, MUTED)
    x = 744; y = 234
    for n, (heading, body) in enumerate(features):
        badge(str(n + 1), x, y + 3, 21, BUTTER)
        text(heading, x + 32, y, 14.1, WHITE, 'Bold')
        end = para(body, x, y + 34, 210, 11.5, MUTED, leading=17)
        assert end <= 610, heading
        y = max(y + 117, end + 21)
    rect(44, 627, 912, 23, PANEL, 3)
    rect(44, 627, 3, 23, BUTTER)
    text(ribbon, 57, 631, 10.1, WHITE, 'Bold')
    footer(page, title + '  /  ' + verb)
    pdf.showPage()


section(2, 'hero', 0, 'Libraries & Sets', 'Every font, in its place.',
        'Libraries hold your fonts. Sets group them by client, project or style, and nest as deep as you like.',
        [('Organise your way', 'Put a font in any number of sets. Add favourites, tags, notes and classifications.'),
         ('Find it fast', 'Search by name, foundry, classification or tag, then save the search as a smart set.'),
         ('Preview without installing', 'Live previews come straight from the font file, PostScript Type 1 included.')],
        'Libraries & Sets / the Editorial library, with Crimson Pro selected.',
        'NOTHING ACTIVATES BY ACCIDENT  /  Looking at a font never installs it in Windows.', 'Organise')

section(3, 'family', 1, 'Families', 'See the whole family at once.',
        'Switch between one row per style and one per family. Open any family to compare all its styles side by side.',
        [('Temporary or Permanent', 'Temporary lasts until you sign out. Permanent comes back every time WBFonts starts.'),
         ('Only what the job needs', 'Activate a single style or a whole family. Clashes with active fonts are caught first.'),
         ('Every detail in view', 'Styles, glyphs and font info on one page, with the active styles marked.')],
        'Families / Plus Jakarta Sans, with three of its fourteen styles active.',
        'A QUIETER FONT MENU  /  Keep fonts out of Windows until a document needs them.', 'Activate')

section(4, 'similar', 2, 'Find Similar', 'Find the font that looks like that one.',
        'Select any font and WBFonts ranks the 200 closest matches by their letterforms.',
        [('Shape, not names', 'Matches come from how the letters are drawn, so a lookalike from another foundry still turns up.'),
         ('Everything you have', 'Search across your libraries, Adobe Fonts and the fonts that come with Windows.'),
         ('Keep the trail', 'Recent searches stay in the sidebar under Similar fonts for 30 minutes.')],
        'Find Similar / the fonts most like Playfair Display Bold, most alike first.',
        'ALTERNATIVES IN SECONDS  /  Find a substitute you already own before you buy another.', 'Compare')

section(5, 'google', 3, 'Google & Adobe', 'Google Fonts and Adobe Fonts, built in.',
        'Browse the whole Google Fonts catalogue beside your own fonts, and see what Creative Cloud has synced.',
        [('One-click downloads', 'Download a Google family and it behaves like any other font in your libraries.'),
         ('Adobe Fonts, kept current', 'Fonts Creative Cloud has synced appear by themselves and stay up to date.'),
         ('Documents open complete', 'Activate the fonts an InDesign, Illustrator, Photoshop or PDF file uses, before you open it.')],
        'Google & Adobe / 1,961 Google Fonts families, most popular first.',
        'PLUG-INS FOR PHOTOSHOP AND INDESIGN  /  Missing fonts activate as a document opens.', 'Discover')

section(6, 'glyphs', 4, 'Glyphs', 'Every character, ready to copy.',
        'Open the glyph browser for every character a font contains, grouped by Unicode block.',
        [('Browse by block', 'Jump between Unicode blocks to see a font\u2019s full coverage, from Basic Latin on.'),
         ('Copy what you need', 'Copy the character itself, or its code point, with one click.'),
         ('Know the details', 'See each character\u2019s code point, block, decimal value and HTML entity.')],
        'Glyphs / EB Garamond Italic, 1,970 characters in 38 blocks.',
        'FROM LIBRARY TO LETTER  /  Five focused views, all on the same library.', 'Inspect')

# ---- 7. Features and repository -------------------------------------------------------------------------------
backdrop()
header('AT A GLANCE  /  FEATURES & REPOSITORY')
text('THE COMPLETE FONT MANAGER', 44, 99, 10, BUTTER, 'Bold')
text('One library. All the essentials.', 44, 122, 39, WHITE, 'Bold')
para('From the first import to handing fonts to a printer, keep every font you own organised and under control.',
     44, 179, 880, 13, MUTED, leading=19)
summary = [
    ('Libraries, sets & smart sets', 'Nested sets, favourites, tags, notes and classifications; save any search as a smart set.'),
    ('Activation', 'Temporary or Permanent activation; name clashes caught first; Windows fonts can be turned off and back on.'),
    ('Find similar & glyphs', 'The 200 closest matches by letterform across every source; every character by Unicode block.'),
    ('Google Fonts & Adobe Fonts', 'The full Google catalogue with one-click downloads; Creative Cloud fonts appear automatically.'),
    ('Adobe documents', 'Activate a document\u2019s fonts before it opens; Photoshop and InDesign plug-ins catch missing fonts.'),
    ('Move from Monotype Connect', 'Import libraries, sets, favourites and classifications, also from Extensis and Suitcase Fusion.'),
    ('Keep it healthy', 'Verify the database and font folder, correct font details inside the file, and undo deletes.'),
    ('Share, hand off & back up', 'One library on two PCs; collect fonts for output with a report; archive everything in one file.'),
]
for i, (heading, body) in enumerate(summary):
    x = 44 + (i % 2) * 466; y = 222 + (i // 2) * 89
    rect(x, y, 446, 78, PANEL, 5)
    rect(x, y + 13, 3, 51, BUTTER, 1)
    text(heading, x + 17, y + 10, 14, WHITE, 'Bold')
    bottom = para(body, x + 17, y + 34, 411, 11, MUTED, leading=15)
    assert bottom <= y + 76, heading
rect(44, 591, 912, 59, '#3E3829', 4)
text('EXPLORE THE PROJECT', 60, 600, 9, BUTTER, 'Bold')
text('github.com/dgoldwas/WBFonts', 60, 617, 16, WHITE, 'Bold')
pdf.linkURL(REPO_URL, (60, H - 641, 410, H - 615), relative=0, thickness=0)
para('Free and open source under the MIT License. Download the installer, read the code, or report a problem there.',
     555, 606, 380, 10.5, MUTED, leading=16)
footer(7, 'Features & repository  /  WBFonts')
pdf.showPage()
pdf.save()

# Render every page for a visual check; the PDF's text stays selectable.
doc = pymupdf.open(PDF_PATH)
assert len(doc) == PAGE_COUNT
thumbs = []
for i, p in enumerate(doc):
    assert len(p.get_text()) > 400
    pix = p.get_pixmap(matrix=pymupdf.Matrix(1.5, 1.5), alpha=False)
    pix.save(QA / f'page-{i + 1}.png')
    thumbs.append(ImageOps.contain(Image.open(QA / f'page-{i + 1}.png').convert('RGB'), (700, 490)))
montage = Image.new('RGB', (1420, 10 + math.ceil(len(thumbs) / 2) * 500), '#697274')
for i, im in enumerate(thumbs): montage.paste(im, (10 + (i % 2) * 710, 10 + (i // 2) * 500))
montage.save(QA / 'all-pages.jpg', quality=95)
print(f'Created {len(doc)} pages: {PDF_PATH}')
