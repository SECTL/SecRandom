"""Rebuild the OOBE font assets from a pristine Macintosh OTF and LXGW WenKai v1.530.

Requires fonttools and skia-pathops. Pass the original Macintosh OTF, LXGW's
LXGWWenKai-Regular.ttf, and its OFL.txt in that order. No build-time dependency.
"""

from argparse import ArgumentParser
from pathlib import Path
import shutil
import xml.etree.ElementTree as ET

import pathops
from fontTools import subset
from fontTools.pens.boundsPen import BoundsPen
from fontTools.pens.qu2cuPen import Qu2CuPen
from fontTools.pens.recordingPen import RecordingPen
from fontTools.pens.t2CharStringPen import T2CharStringPen
from fontTools.pens.transformPen import TransformPen
from fontTools.svgLib.path import parse_path
from fontTools.ttLib import TTFont


APP = Path(__file__).resolve().parents[2] / 'SecRandom'
FONTS = APP / 'Assets/Fonts'

# The original phrase glyphs exceed Skia's raster bounds. These boundaries
# fall between contours, preserving the art and spacing of the source.
PHRASES = (
    ('welcome.chineseSimplified', '欢迎使用', (0, 3400, 6400, 9450, 12435)),
    ('welcome.japanese', 'ようこそ', (0, 2500, 4500, 6600, 9141)),
    ('hello.japanese', 'こんにちは', (0, 2250, 5000, 7375, 9800, 12573)),
)

# Original stroke drawings for the four Chinese completion characters missing
# from Macintosh. Coordinates are in a 1000-unit cell, y increasing down.
# Rounded ends, uneven stroke widths and a shallow slant match its greetings.
COMPLETION_STROKES = {
    '一': (
        (109, 'M106 493 C292 510 646 454 885 442'),
    ),
    '切': (
        (88, 'M88 380 C198 342 317 317 420 306'),
        (106, 'M254 149 C225 260 201 446 190 549 C184 633 232 645 384 550'),
        (98, 'M477 276 C583 258 762 232 870 234 C873 399 823 741 757 805 C727 832 698 789 674 756'),
        (104, 'M660 274 C636 511 549 727 396 831'),
    ),
    '就': (
        (83, 'M287 104 C304 129 319 157 323 182'),
        (80, 'M89 252 C219 231 364 208 492 204'),
        (78, 'M160 335 C163 382 172 435 183 482'),
        (74, 'M178 338 C258 324 356 304 435 309 L406 451 L183 482'),
        (86, 'M298 483 C307 574 310 679 297 761 C293 795 266 805 226 765'),
        (79, 'M187 590 C158 636 124 674 87 701'),
        (76, 'M392 568 C418 590 435 612 455 649'),
        (88, 'M522 380 C626 357 788 323 904 315'),
        (96, 'M723 146 C697 458 632 658 491 818'),
        (102, 'M744 458 C733 568 705 727 733 773 C762 824 899 820 921 714'),
        (76, 'M815 147 C841 171 866 197 877 226'),
    ),
    '绪': (
        (92, 'M267 107 C228 205 172 284 114 360 C167 361 223 344 272 327'),
        (89, 'M325 236 C261 369 182 476 112 554 C171 555 248 528 323 500'),
        (94, 'M93 731 C172 695 244 666 332 642'),
        (88, 'M474 239 C567 218 680 213 744 203'),
        (93, 'M625 108 C622 197 606 306 590 396'),
        (87, 'M416 426 C566 398 744 377 907 371'),
        (97, 'M838 141 C807 324 594 521 398 621'),
        (83, 'M535 555 C537 662 541 776 551 859'),
        (88, 'M541 552 C633 540 740 520 849 520 C847 628 830 763 812 837'),
        (73, 'M551 683 C635 674 725 658 819 655'),
        (80, 'M555 824 C639 819 733 805 814 806'),
    ),
}


def add_glyph(font, char, advance, draw):
    name = f'oobe.uni{ord(char):04X}'
    top = font['CFF '].cff.topDictIndex[0]
    order = font.getGlyphOrder()
    if name in order:
        raise ValueError('Pass the pristine Macintosh font as the input')

    outline = RecordingPen()
    draw(outline)
    bounds = BoundsPen(None)
    outline.replay(bounds)
    pen = T2CharStringPen(advance, None)
    outline.replay(pen)
    char_string = pen.getCharString(private=top.Private, globalSubrs=font['CFF '].cff.GlobalSubrs)
    char_string.compile()
    top.CharStrings.charStrings[name] = len(top.CharStrings.charStringsIndex)
    top.CharStrings.charStringsIndex.append(char_string)
    top.charset.append(name)
    font.setGlyphOrder(top.charset)
    font['hmtx'].metrics[name] = (advance, round(bounds.bounds[0]))
    for table in font['cmap'].tables:
        if table.isUnicode():
            table.cmap[ord(char)] = name


def get_contours(glyph):
    recording = RecordingPen()
    glyph.draw(recording)
    contours = []
    for command, points in recording.value:
        if command == 'moveTo':
            contours.append([])
        contours[-1].append((command, points))
    return contours


def split_phrase(font, source, text, boundaries):
    contours = get_contours(font.getGlyphSet()[source])
    for index, char in enumerate(text):
        name = f'oobe.uni{ord(char):04X}'
        if name in font.getGlyphOrder():
            continue  # Both Japanese greetings contain こ.
        left, right = boundaries[index:index + 2]
        outline = RecordingPen()
        transform = TransformPen(outline, (1, 0, 0, 1, -left, 0))
        for contour in contours:
            xs = [x for _, points in contour for x, _ in points]
            if left <= min(xs) < right:
                if max(xs) > right:
                    raise ValueError(f'{source}: a contour crosses a boundary for {char}')
                for command, points in contour:
                    getattr(transform, command)(*points)
        add_glyph(font, char, right - left, outline.replay)


def draw_completion(pen, strokes):
    shape = pathops.Path()
    for width, data in strokes:
        stroke = pathops.Path()
        parse_path(data, stroke.getPen())
        stroke.stroke(width, pathops.LineCap.ROUND_CAP, pathops.LineJoin.ROUND_JOIN, 4)
        shape.addPath(stroke)
    shape.convertConicsToQuads(0.15)
    shape.simplify()
    transform = TransformPen(pen, (3, 0, 0, -3, 0, 2550))
    shape.draw(Qu2CuPen(transform, max_err=0.15, all_cubic=True))


def prepare_macintosh(source):
    font = TTFont(source, recalcTimestamp=False)
    for glyph, text, boundaries in PHRASES:
        split_phrase(font, glyph, text, boundaries)
    for char, strokes in COMPLETION_STROKES.items():
        add_glyph(font, char, 3000, lambda pen: draw_completion(pen, strokes))
    output = FONTS / 'MacintoshSkeletal/MacintoshSkeletalFilled.otf'
    font.save(output)
    with TTFont(output) as exported:
        cmap = exported.getBestCmap()
        glyphs = exported.getGlyphSet()
        for codepoint, name in cmap.items():
            if name.startswith('oobe.'):
                bounds = BoundsPen(None)
                glyphs[name].draw(bounds)
                if bounds.bounds is None or glyphs[name].width <= 0:
                    raise ValueError(f'{chr(codepoint)} has no usable exported outline')
        return cmap


def prepare_fallback(source, license_path, primary_cmap):
    headings = {'C_WelcomeGreeting', 'C_WelcomeTitle', 'C_CompleteGreeting'}
    missing = set()
    for path in (APP / 'Langs/FirstRunOobe').glob('Resources*.resx'):
        for row in ET.parse(path).getroot().findall('data'):
            if row.attrib['name'] in headings:
                missing.update(ord(c) for c in row.findtext('value') if ord(c) not in primary_cmap)

    font = TTFont(source, recalcTimestamp=False)
    options = subset.Options()
    options.name_IDs = ['*']
    options.name_legacy = True
    options.name_languages = ['*']
    subsetter = subset.Subsetter(options=options)
    subsetter.populate(unicodes=missing)
    subsetter.subset(font)
    if missing - font.getBestCmap().keys():
        raise ValueError('The fallback does not cover every localized heading')

    family = 'SecRandom Oobe Handwriting'
    postscript = 'SecRandomOobeHandwriting-Regular'
    names = {1: family, 2: 'Regular', 3: postscript, 4: f'{family} Regular',
             6: postscript, 16: family, 17: 'Regular'}
    for name in font['name'].names:
        if name.nameID in names:
            name.string = names[name.nameID].encode(name.getEncoding())

    output = FONTS / 'OobeHandwriting'
    output.mkdir(exist_ok=True)
    font.save(output / 'OobeHandwriting.ttf')
    shutil.copyfile(license_path, output / 'OFL.txt')


if __name__ == '__main__':
    parser = ArgumentParser(description=__doc__)
    parser.add_argument('macintosh', type=Path)
    parser.add_argument('wenkai', type=Path)
    parser.add_argument('ofl', type=Path)
    arguments = parser.parse_args()
    primary_cmap = prepare_macintosh(arguments.macintosh)
    prepare_fallback(arguments.wenkai, arguments.ofl, primary_cmap)
