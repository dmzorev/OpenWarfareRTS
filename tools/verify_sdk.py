"""Pack the public projects, then consume them without repository or project references."""
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
from xml.sax.saxutils import quoteattr

root = Path(__file__).resolve().parents[1]
version = '0.1.0-preview.15'
feed = root / 'artifacts' / 'packages'
projects = ['libs/DeclarativeContent'] + ['src/OpenWarfareRTS.' + module for module in
    ('Core', 'Navigation', 'Gameplay', 'AI', 'Content', 'Game', 'Network', 'Game.Network', 'Godot')]


def run(*args, cwd=root):
    subprocess.run(['dotnet', *args], cwd=cwd, check=True)


def main():
    feed.mkdir(parents=True, exist_ok=True)
    source = os.environ.get('OPENRTS_NUGET_SOURCE')
    # Populate the SDK and source generator dependencies even on the first checkout.
    run('restore', 'sandbox3d/OpenWarfareRTS.Sandbox3D.csproj', '--disable-build-servers', '-m:1',
        *(['--source', source] if source else []))
    for folder in projects:
        path = root / folder
        run('pack', str(path / (path.name + '.csproj')), '-c', 'Release', '-o', str(feed),
            '--disable-build-servers', '-m:1', '-p:Version=' + version,
            *(['-p:RestoreSources=' + source] if source else []))
    with tempfile.TemporaryDirectory(prefix='openwarfare-consumer-') as tmp:
        app = Path(tmp) / 'app'
        shutil.copytree(root / 'tests/PackageConsumer', app, ignore=shutil.ignore_patterns('obj', 'bin'))
        # A fresh package cache and local sources prevent accidentally resolving a previously installed engine.
        os.environ['NUGET_PACKAGES'] = str(Path(tmp) / 'packages')
        os.environ['OpenWarfareVersion'] = version
        shutil.copy2(root / 'global.json', tmp)
        # Godot.NET.Sdk is resolved before restore. Give the SDK resolver the same offline feeds.
        (Path(tmp) / 'NuGet.Config').write_text(
            '<configuration><packageSources><clear/>'
            f'<add key="engine" value={quoteattr(str(feed))}/>'
            f'<add key="dependencies" value={quoteattr(str(root / ".packages"))}/>'
            '</packageSources></configuration>', encoding='utf-8')
        run('restore', '-p:NuGetAudit=false', cwd=app)
        run('run', '--no-restore', '--disable-build-servers', cwd=app)
        for profile in ('Full', 'Audio', 'Controls', 'Rendering', 'Maps'):
            godot = Path(tmp) / profile
            shutil.copytree(root / 'tests/GodotPackageConsumer', godot, ignore=shutil.ignore_patterns('.godot', 'Shared'))
            run('build', '--disable-build-servers', '-p:NuGetAudit=false', '-p:Profile=' + profile, cwd=godot)
    print(f'PASS OpenWarfare {version} in {feed}')


if __name__ == '__main__':
    main()
