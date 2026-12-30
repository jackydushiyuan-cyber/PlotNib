"""Build and verify local, explicitly enumerated PlotNib packages. Never upload them."""
from __future__ import annotations

import argparse
from hashlib import sha256
import io
import subprocess
import json
import os
from pathlib import Path
import posixpath
import re
import runpy
import stat
import tempfile
from urllib.parse import unquote
import xml.etree.ElementTree as ET
import zipfile

ROOT = Path(__file__).resolve().parent
DIST, BUILD = ROOT/'dist', ROOT/'build'
BRAND = 'PlotNib'
VERSION = ET.parse(ROOT/'PackageContents.xml').getroot().get('AppVersion')
if not re.fullmatch(r'\d+\.\d+\.\d+', VERSION):
    raise ValueError('Invalid application version')
MODULES = f'Contents/v{VERSION}/'
FILES = ['PackageContents.xml', MODULES+'PlotNib.dll', MODULES+'collaborate.html']


def group(prefix, words):
    return [prefix+item for item in words.split()]


# Do not glob the workspace into either package. Keep untracked diagrams, account
# data, experiments, personal editions of the workbench and SDKs outside both.
COMMON = [
    'LICENSE', 'THIRD_PARTY_NOTICES.md', 'SECURITY.md', 'CONTRIBUTING.md', 'SIGNING.md', 'QUALIFICATION.md',
    *group('tools/live/', '''live.py assistants.py model_api.py models.md ideas.js ideas.css research.py research.js research.css jobs.py cad_edit.py cad_live.cs Publish.cs
                             design.py course.py course_draw.py course_check.py course_scan.py course_package.py
                             course-ui.js course.css native_route.py native_build.py native_finish.py native-guide.md design.template design.md panel.js panel.css README.md'''),
    'AGENTS.md', 'tools/core_console.py', 'tools/navigation.ps1',
    'README.md', '轴线协作.md', 'Git与图纸版本.md', '项目与工作副本.md', '技术路线与持续验收.md', '五图协作入门.md',
    *group('skills/plotnib/', 'SKILL.md references/assistant.md references/plan.md references/office.md references/trial.md references/course.md'),
    *group('skills/plotnib/references/', 'start.md building.md edit.md output.md versions.md lookup.md navigation.md'),
    *group('web/vendor/', 'LUCIDE-LICENSE.txt COPYING.GPLv3'),
    *group('tests/', 'bridge/demo.json design/project.json design/scope.json brief/office-manual.json '
                     'office/seats/README.md set/README.md'),
    'examples/study.json',
    *group('tools/', '''office-brief/brief.py office-brief/README.md design-review/review.py design-review/README.md
                       set-comments/axis_focus.py set-comments/comments.py set-comments/delta.py set-comments/README.md set-comments/selected.py set-comments/handoff.json
                       assistant/prepare.py assistant/edits.py assistant/README.md
                       window-review/bridge.py window-review/README.md trial/trial.py trial/README.md'''),
]
SOURCE = [
    'tools/qualify.py', 'tools/signing.ps1', 'tests/test_qualification.py',
    'tests/signing_probe.ps1', 'tests/installer/real.ps1',
    *group('.github/', 'workflows/windows.yml ISSUE_TEMPLATE/bug.yml ISSUE_TEMPLATE/feature.yml PULL_REQUEST_TEMPLATE.md'),
    'tools/live/Start.cs', 'tests/live_design.py', 'tests/live_design.cjs', 'tests/live_panel.cjs',
    'tests/test_course.py', 'tests/live_course.cjs', 'tests/test_sampling.py', 'tests/live_ideas.cjs',
    'tests/test_light.py', 'tests/live_research.cjs',
    'src/CourseDraft.cs', 'src/CourseLibrary.cs',
    'src/ClockCommands.cs', 'src/CollaborationTime.cs', 'tests/ClockTests.cs', 'tests/clock_cad.py',
    'tests/live_cad.py', 'tests/live_jobs.py',
    '.gitattributes', '.gitignore', 'PackageContents.xml', 'build.ps1', 'install.ps1', 'release.py',
    *group('src/', '''CadShapes.cs Changes.cs Commands.cs Context.cs DialogLayout.cs EditPlan.cs History.cs
        ConceptPage.cs FurnitureSelection.cs OfficeCatalogue.cs OfficeFurniture.cs
        SetView.cs SetViewCache.cs XrefAudit.cs
        InheritedLinks.cs Journal.cs Ledger.cs ObjectLinks.cs OfficeBrief.cs OfficeCommands.cs OfficeDraft.cs OfficeSymbols.cs AxisLinks.cs AxisReview.cs
        NavQuery.cs Navigation.cs NavPanel.cs NavBridge.cs Studio.cs
        Panel.cs Project.cs ProjectCommands.cs ProjectPage.cs ProjectRestore.cs ProjectUI.cs Proposal.cs
        TrialCommands.cs TrialDrawing.cs TrialPlan.cs TrialStore.cs Version.cs WindowCommands.cs WindowEvidence.cs
        WindowMatching.cs WindowReviewModel.cs WindowReviewSession.cs WindowUI.cs WorkCommands.cs Workspace.cs
        Worktrees.cs WorkUI.cs'''),
    *group('web/', '''axis-review.template bindings.js bundle.py criteria.js decode.js geometry.js office-data.js office-rules.js
        concept.py concept.template concept.css concept.js concept-model.js concept-comparison.png
        set-view.css set-view.py set-canvas.js set-model.js set-app.js set-check.js set-edits.js set.template studio.js studio.css
        set-handoff.js set-handoff.css lesson/view.json lesson/comments.json lesson/edits-generic.json
        office-view.js office.css office.js office.py office.template project.js style.css symbols.js symbols.css tasks.js trial.css
        trial.js trial-ui.js vendor/lucide.json view.js window-criteria.js windows.css windows.js workspace.js'''),
    *group('tests/', '''ClosedFixture.cs ClosedOffice.cs ClosedProject.cs HistoryTests.cs ObjectLinksTests.cs NavQueryTests.cs
        ProjectTests.cs WindowEvidenceTests.cs WindowMatchingTests.cs WindowReviewTests.cs
        set/proxy.cjs set/studio.cjs decode-ui/test.cjs xref/README.md xref/run.ps1 xref/XrefTests.cs
        public-dwg/run.py public-dwg/samples.json public-dwg/probe.cjs public-dwg/README.md
        criteria.cjs git_baseline.py host.py axis_host.py test_axis_focus.py test_native_route.py test_native_build.py test_native_finish.py office-page.cjs office-review.cjs office_start.py office_workflow.py page.cjs
        furniture-page.cjs furniture_host.py office/test_concept_layouts.py office/concept-model.cjs office/concept-page.cjs
        dialogs/OfficeDialogTests.cs dialogs/README.md dialogs/run.ps1
        set/checks.cjs set/checks.py
        SetViewChecks.cs setview_host.py comments/test_comments.py comments/test_delta.py comments/cache_probe.py
        release_receipts.py test_core_console.py external_host.py
        projects.py regression.ps1 trial-page.cjs trial_host.py window-page.cjs window_host.py workflows.py
        bridge/test_bridge.py brief/BriefProbe.cs brief/brief.cjs brief/run.ps1 brief/test_cli.py
        design/test_review.py evidence/host.py evidence/README.md evidence/RegistrationTests.cs
        forms/LayoutTests.cs forms/README.md forms/run.ps1 index/check.py index/Fixture.cs index/run.ps1
        installer/run.ps1 installer/README.md links/InheritanceTrial.cs links/LinkProcessTests.cs
        links/README.md links/SnapshotRaceTests.cs matching/make_fixtures.py matching/ObservationChecks.cs
        matching/README.md matching/run.ps1 matching/test_fixture_console.py
        office/geometry_audit.py office/layouts.py office/make_office.py office/OfficeDraftTests.cs
        office/pack.py office/native_symbols.py office/native_sheet.py office/packed_host.py office/README.md office/test_office.py
        office/FurnitureTests.cs office/seats/run.py office/seats/SeatTests.cs
        office/cross_views.py office/cross_views.md plot/office_plot.py plot/README.md start/README.md
        trial/audit/ReceiveAudit.cs trial/audit/TrialAudit.cs trial/cad/README.md trial/cad/run.py
        trial/cad/TrialTests.cs trial/interop/check.py trial/interop/Probe.cs trial/README.md
        trial/test_cli.py trial/TrialPlanTests.cs trial/TrialStoreTests.cs trial/web.cjs'''),
    *group('tests/', '''set/real-roundtrip.cjs set/selection.cjs set/set-page-cases.cjs set/replies.cjs set/first-steps.cjs
        comments/test_selected.py assistant/test_prepare.py assistant/agy_discovery.py assistant/codex_discovery.py
        assistant/Launcher.md assistant/launcher.ps1 assistant/LauncherTests.cs
        assistant/test_edits.py assistant/check_edits.cjs
        native/run.py native/NativeChecks.cs native/README.md
        perf/HistoryWorkload.cs perf/run.ps1 perf/README.md perf/host_check.py perf/CadHistory.cs
        assistant/LauncherProbe.cs assistant/LauncherProbe.md assistant/test_handoff.py assistant/check_handoff.cjs'''),
    'tools/assistant/Launcher.cs',
    *group('tools/project-index/', 'build.ps1 Export.cs index.py README.md'),
    'examples/speckle-review.cjs',
    *group('examples/window-review/', 'observations.json README.md review.py suggest.py test_review.py test_suggest.py'),
]
BINARY = ['install.ps1', 'bundle.sha256', 'office-start.html', 'concept.html', 'window-review-demo.html', 'first-steps.html',
          *('PlotNib.bundle/'+name for name in FILES)]
CORE = {'build.ps1', 'install.ps1', 'PackageContents.xml'}
COMPILE = CORE | {'tests/bridge/demo.json', 'tests/design/project.json', 'tools/set-comments/handoff.json',
                  'tests/office/layouts.py', 'tests/office/pack.py'}
CODE = {'.cs','.json','.py','.js','.cjs','.ps1','.css','.txt','.template','.gplv3'}


def require(ok, reason):
    if not ok:
        raise ValueError(reason)


def plain(path):
    path = Path(path)
    require(path.is_relative_to(ROOT) and '..' not in path.parts, f'Unexpected path {path}')
    current = ROOT
    for part in path.relative_to(ROOT).parts:
        current /= part
        info = current.lstat()
        require(not stat.S_ISLNK(info.st_mode) and not getattr(info, 'st_file_attributes', 0)
                & stat.FILE_ATTRIBUTE_REPARSE_POINT, f'Unexpected link {current}')
    return path


def read(path):
    file = plain(path)
    require(file.is_file(), f'Not a regular file {file}')
    return file.read_bytes()


def digest(data):
    return sha256(data).hexdigest()


def check_notices(files):
    # Windows checkout line endings must not cause the license text to drift.
    for name, expected in (
        ('LICENSE', 'cfc7749b96f63bd31c3c42b5c471bf756814053e847c10f3eb003417bc523d30'),
        ('web/vendor/LUCIDE-LICENSE.txt', 'b495047bd93a9b06913511076f504daba17d5bbeb3e0650f3bb53a4220329c57'),
        ('web/vendor/COPYING.GPLv3', '3972dc9744f6499f0f9b2dbf76696f2ae7ad8af9b23dde66d6af86c9dfb36986'),
    ):
        require(digest(files.get(name, b'').replace(b'\r\n', b'\n')) == expected,
                f'Incorrect license: {name}')
    notices = files.get('THIRD_PARTY_NOTICES.md', b'')
    require(all(part in notices for part in (b'Apache-2.0', b'Lucide', b'OpenSSL', b'CPython',
                                              b'libredwg-web', b'concept-comparison.png')),
            'Incomplete third-party notices: THIRD_PARTY_NOTICES.md')
    if any(name.startswith('runtime/') for name in files):
        require(digest(files.get('runtime/LICENSE.txt', b'')) ==
                '935cf13e19f8c31b497d20b05d73623431a226b230c3599bc30fa3348979bc68',
                'Incorrect license: runtime/LICENSE.txt')


def markdown_prose(path, text):
    # PowerShell casts such as [int](Read-Host ...) are not Markdown links.
    fence = None
    for line in text.splitlines():
        if fence is None:
            opening = re.match(r' {0,3}(`{3,}|~{3,})(.*)', line)
            if not opening or (opening[1][0] == '`' and '`' in opening[2]):
                yield line
                continue
            marker = opening[1]
            fence = re.compile(r' {0,3}%s{%d,}[ \t]*' % (marker[0], len(marker)))
        elif fence.fullmatch(line):
            fence = None
    require(fence is None, f'Unclosed Markdown code fence: {path}')


def check_doc_links(files):
    """Resolve this project's inline Markdown links against the ZIP, never the development tree."""
    targets = set(files)
    targets.update(posixpath.dirname(k) for k in files if '/' in k)
    for path, content in files.items():
        if not path.endswith('.md'):
            continue
        prose = '\n'.join(markdown_prose(path, content.decode('utf-8-sig')))
        for raw in re.findall(r'\]\((<[^>\n]+>|[^)\n]+)\)', prose):
            link = raw.strip().removeprefix('<').removesuffix('>')
            if link.lower().startswith(('https://', 'http://', 'mailto:', '#')):
                continue
            rel = unquote(link.split('#', 1)[0])
            dest = posixpath.normpath(posixpath.join(posixpath.dirname(path), rel))
            require(rel and dest in targets, f'Missing local documentation target: {path} -> {link}')


def signed_list(raw, expected, files, label):
    found = {}
    for line in raw.decode('utf-8-sig').splitlines():
        value, name = line.split('  ', 1)
        name = name.replace('\\','/')
        require(name in expected and name not in found and re.fullmatch('[A-F0-9]{64}', value),
                f'Unexpected or repeated {label} entry {name}')
        found[name] = value.lower()
    require(found.keys() == expected, f'Missing {label} inputs {sorted(expected - found.keys())}')
    for rel, value in found.items():
        require(digest(files[rel]) == value, f'Changed since {label}: {rel}')


def check():
    items = COMMON + SOURCE
    require(len(items) == len({k.casefold() for k in items}), 'Duplicate source path')
    data = {k:read(ROOT/k) for k in items}
    built = {k:read(BUILD/k) for k in BINARY}
    compiled = COMPILE | {k for k in data if k.startswith(('src/', 'web/'))}
    tested = CORE | {k for k in data if k.startswith(('src/', 'web/', 'tests/', 'tools/', 'examples/'))
                     and Path(k).suffix.lower() in CODE}
    # Bind each receipt to its output. A previous DLL and its matching
    # bundle.sha256 can otherwise be paired with a newer source tree.
    report_bytes = read(BUILD/'regression.json')
    for name, inputs, outputs, label in (
        ('inputs.sha256', compiled, {'build/bundle.sha256': built['bundle.sha256']}, 'build'),
        ('regression.sha256', tested, {'build/regression.json': report_bytes}, 'regression'),
    ):
        signed_list(read(BUILD/name), inputs | outputs.keys(), {**data, **outputs}, label)
    report = json.loads(report_bytes)
    suites = re.findall(r"^\s*Invoke-RegressionSuite '([^']+)'", data['tests/regression.ps1'].decode('utf-8-sig'), re.M)
    require(report.get('status') == 'passed' and suites and
            [r['name'] for r in report['suites']] == suites and
            all(r['status'] == 'passed' for r in report['suites']), 'Run the complete tests/regression.ps1 first')
    bundle = {k:built['PlotNib.bundle/'+k] for k in FILES}
    signed_list(built['bundle.sha256'], set(FILES), bundle, 'bundle')
    require(bundle[FILES[0]] == data[FILES[0]] and built['install.ps1'] == data['install.ps1'],
            'Rebuild the application manifest and installer')
    doc = ET.fromstring(data['PackageContents.xml'])
    require(doc.get('AppVersion') == VERSION and
            doc.find('Components/ComponentEntry').get('ModuleName') == './'+FILES[1], 'Wrong module version')
    # Autodesk and older installers identify the product independently of its display name.
    require(doc.get('Name') == 'PlotNib' and doc.get('UpgradeCode') == '{601F3934-6CEC-4B2A-AD09-268D67C1A887}' and
            doc.find('Components/ComponentEntry').get('AppName') == 'PlotNib', 'Incompatible AutoCAD identity')
    commands = [c.get('Global') for c in doc.findall('.//Command')]
    registered = [key for k, raw in data.items() if k.startswith('src/')
                  for key in re.findall(r'\[CommandMethod\("([A-Z0-9]+)"',raw.decode('utf-8-sig'))]
    require(commands and sorted(commands) == sorted(registered) and len(set(commands)) == len(commands),
            'CAD command declarations differ from the manifest')
    for key in ('AssemblyVersion', 'AssemblyFileVersion'):
        require(f'{key}("{VERSION}.0")'.encode() in data['src/Version.cs'], 'Wrong assembly metadata')
    require(f'AssemblyProduct("{BRAND}")'.encode() in data['src/Version.cs'], 'Wrong product name')
    # Independently regenerate the blank, offline templates. A private session,
    # an optional decoder, or a stale example must never replace a distribution file.
    web = runpy.run_path(str(ROOT/'web/bundle.py'))
    office = runpy.run_path(str(ROOT/'web/office.py'))
    packed, counts = runpy.run_path(str(ROOT/'tests/office/pack.py'))['build']()
    require(packed == read(BUILD/'office.bin') and counts[0] == 210, 'Unexpected office data')
    require(web['standalone']().encode() == bundle[FILES[2]], 'Not the blank, decoder-free template')
    require(web['demo']().encode() == built['window-review-demo.html'], 'Unexpected demo snapshot')
    require(office['standalone'](packed).encode() == built['office-start.html'], 'Unexpected office page')
    templates = runpy.run_path(str(ROOT/'web/set-view.py'))
    viewer = templates['standalone']().encode()
    require(templates['tutorial']().encode() == built['first-steps.html'], 'Unexpected first-run content')
    visual = runpy.run_path(str(ROOT/'web/concept.py'))
    variants = visual['resources'](packed)
    require(visual['standalone'](variants).encode() == built['concept.html'], 'Unexpected design page')
    for resource in (*variants, built['concept.html'], built['office-start.html'], bundle[FILES[2]], viewer, data['web/axis-review.template']):
        require(resource and bundle[FILES[1]].count(resource) == 1, 'Missing or stale DLL resource')
    # The loopback viewer must always be generated from trusted distribution
    # sources. The project supplies JSON, never executable HTML or a DLL.
    live_inputs=group('src/', '''History.cs Changes.cs Journal.cs Ledger.cs Project.cs ProjectRestore.cs
                                Worktrees.cs ObjectLinks.cs InheritedLinks.cs''')+group('web/', '''
        set-view.py set.template set-view.css set-handoff.css vendor/lucide.json geometry.js view.js criteria.js
        trial.js set-model.js set-check.js set-canvas.js set-edits.js set-handoff.js set-app.js studio.js studio.css''')
    package = {**{k:data[k] for k in COMMON+live_inputs}, **built}
    check_notices(data)
    check_notices(package)
    check_doc_links(data)
    check_doc_links(package)
    print(f'Checked {len(commands)} commands, {len(suites)} suites, {len(compiled)} build inputs, {len(tested)} regression inputs')
    return data, package


EMBEDDABLE_SHA = '52b9775fe08eb7344068fb2ea161482cd78fdccbbe921603271cd60aaaec5964'


def pdf_runtime(data,times):
    # Only ship the tested pure Python code and its license, from a trusted
    # local interpreter. Do not collect caches, package metadata or user files.
    from importlib.metadata import distribution
    pkg=distribution('pypdf')
    require(pkg.version=='6.21.4','Install the tested pypdf 6.21.4 release for --with-pdf')
    raw={str(f).replace('\\','/'):pkg.locate_file(f).read_bytes() for f in pkg.files
         if str(f).replace('\\','/').endswith(('.py','/LICENSE'))}
    index=b''.join(k.encode()+b'\0'+sha256(raw[k]).digest() for k in sorted(raw))
    require(digest(index)=='9acdd19b0523a99e95a3c90a321c5b2b1fee725483bcdcef7c24735af1b8fc08',
            'Unrecognised pypdf code or license')
    for k,content in raw.items():
        dest='runtime/'+('pypdf-LICENSE.txt' if k.endswith('/LICENSE') else k)
        require(dest not in data,'Duplicate PDF component')
        data[dest]=content
        times[dest]=zipfile.ZipInfo.from_file(pkg.locate_file(k)).date_time


def portable(folder, source, binary, embedded, with_pdf=False, launchers=None):
    # Keep the interpreter separate from AutoCAD. The release command never
    # downloads a runtime and never executes a compiler supplied by the input ZIP.
    blob = embedded.read_bytes()
    require(digest(blob) == EMBEDDABLE_SHA, 'Expected unmodified CPython 3.14.11 embeddable amd64 ZIP')
    data = dict(binary)
    times = {}
    with zipfile.ZipFile(io.BytesIO(blob)) as z:
        for entry in z.infolist():
            name = entry.filename
            require(re.fullmatch(r'[A-Za-z0-9_.-]+', name) and name not in ('.', '..'), 'Unsafe runtime file name')
            key = 'runtime/'+name
            require(key not in data, 'Duplicate runtime entry')
            data[key] = z.read(entry)
            times[key] = entry.date_time
    require({'runtime/python.exe','runtime/python314.zip','runtime/LICENSE.txt'} <= data.keys(),
            'Incomplete embedded runtime')
    if with_pdf:
        pdf_runtime(data,times)
    if launchers is None:
        launchers = build_launchers(folder, source)
    require(set(launchers) == {'PlotNib.exe', 'PlotNibAssistant.exe'}, 'Missing or unexpected launcher')
    data.update(launchers)
    for name in launchers:
        times[name] = zipfile.ZipInfo.from_file(folder/name).date_time
    return archive(folder, 'Windows-x64-portable', data, times)


def build_launchers(folder, source):
    data = {}
    # Build directly from the checked source bytes to keep the tested source
    # and compilation input identical. Compile outside the working copy.
    code = folder/'Launcher.cs'
    metadata = folder/'Version.cs'
    metadata.write_bytes(source['src/Version.cs'])
    code.write_bytes(source['tools/assistant/Launcher.cs'])
    exe = folder/'PlotNibAssistant.exe'
    compiler = Path(os.environ['WINDIR'])/'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
    subprocess.run([str(compiler), '/nologo', '/codepage:65001', '/utf8output', '/optimize+',
                    '/platform:x64', '/target:winexe', '/reference:System.Runtime.Serialization.dll',
                    '/reference:System.Windows.Forms.dll', '/reference:System.Drawing.dll',
                    '/out:'+str(exe), str(code), str(metadata)], cwd=folder, check=True, timeout=90)
    data[exe.name] = exe.read_bytes()
    require(data[exe.name].startswith(b'MZ'), 'Invalid Windows launcher')
    code.write_bytes(source['tools/live/Start.cs'])
    exe=folder/(BRAND+'.exe')
    subprocess.run([str(compiler),'/nologo','/codepage:65001','/utf8output','/optimize+','/platform:x64',
                    '/reference:System.Windows.Forms.dll','/reference:System.Drawing.dll',
                    '/out:'+str(exe),str(code),str(metadata)],cwd=folder,check=True,timeout=90)
    data[exe.name] = exe.read_bytes()
    require(data[exe.name].startswith(b'MZ'), 'Invalid live launcher')
    return data


def archive(folder, kind, data, times=None):
    check_notices(data)
    path = folder/f'{BRAND}-{VERSION}-{kind}.zip'
    require(len(data) == len({name.casefold() for name in data}), 'Duplicate output path')
    with zipfile.ZipFile(path, 'x', zipfile.ZIP_DEFLATED, compresslevel=8) as z:
        for name, content in sorted(data.items()):
            info = zipfile.ZipInfo(BRAND+'/'+name)
            info.compress_type = zipfile.ZIP_DEFLATED
            info.external_attr = 0o100644 << 16
            # ZipInfo's default is the ZIP format epoch. Use source filesystem
            # timestamps for archive entries, without changing the actual files.
            src = (BUILD if kind != 'source' and name in BINARY else ROOT)/name
            info.date_time = times[name] if times and name in times else zipfile.ZipInfo.from_file(src).date_time
            z.writestr(info, content, compresslevel=8)
    with zipfile.ZipFile(path) as z:
        require(z.testzip() is None and len(z.namelist()) == len(data), 'ZIP verification failed')
        for name, content in data.items():
            require(z.read(BRAND+'/'+name) == content, f'ZIP mismatch {name}')
    return path


def main():
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument('--with-pdf',action='store_true',help='Include verified local pypdf 6.21.4 in the portable build')
    parser.add_argument('--python-embed', type=Path,
                        help='Also build the portable edition using the official CPython 3.14.11 amd64 embed ZIP')
    args = parser.parse_args()
    require(not args.with_pdf or args.python_embed,'Use --with-pdf together with --python-embed')
    source, binary = check()
    DIST.mkdir(exist_ok=True)
    plain(DIST)
    with tempfile.TemporaryDirectory(dir=DIST, prefix='.pack-') as folder:
        folder = Path(folder)
        packages = [archive(folder, 'AutoCAD2024-x64', binary), archive(folder, 'source', source)]
        if args.python_embed:
            packages.append(portable(folder, source, binary, args.python_embed,args.with_pdf))
        checks = ''.join(digest(path.read_bytes())+'  '+path.name+'\n' for path in packages)
        receipts = [folder/f'SHA256SUMS-{VERSION}.txt', folder/'SHA256SUMS.txt']
        for f in receipts:
            f.write_text(checks, encoding='utf8', newline='\n')
        for f in packages+receipts:
            if (DIST/f.name).exists():
                plain(DIST/f.name)
            os.replace(f, DIST/f.name)
        print(checks, end='')


if __name__ == '__main__':
    main()
