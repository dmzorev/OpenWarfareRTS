"""Run the .NET checks after the development script has built the solution."""
import argparse
import os
from pathlib import Path
import subprocess
import sys

ROOT = Path(__file__).resolve().parent.parent
ENGINE_TESTS = 'tests/OpenWarfareRTS.Tests'
NETWORK_TESTS = 'tests/OpenWarfareRTS.Network.Tests'

NAVIGATION_INPUTS = (
    'src/OpenWarfareRTS.Core/',
    'src/OpenWarfareRTS.Navigation/',
    'src/OpenWarfareRTS.Gameplay/OpenWarfareRTS.Gameplay.csproj',
    'src/OpenWarfareRTS.Gameplay/GlobalUsings.cs',
    'src/OpenWarfareRTS.Gameplay/Definitions/',
    'src/OpenWarfareRTS.Gameplay/Geometry/',
    'src/OpenWarfareRTS.Gameplay/Orders/',
    'src/OpenWarfareRTS.Gameplay/Recovery/',
    'src/OpenWarfareRTS.Gameplay/Simulation/',
    'src/OpenWarfareRTS.Content/Catalogs/LocomotionCatalog.cs',
    'src/OpenWarfareRTS.Content/Catalogs/UnitCatalog',
    'src/OpenWarfareRTS.Content/Configuration/',
    'src/OpenWarfareRTS.Content/Maps/',
    'src/OpenWarfareRTS.Content/OpenWarfareRTS.Content.csproj',
    'libs/DeclarativeContent/',
    'sandbox/Scenarios/NavigationScenario.cs',
    'sandbox/content/test/',
    'tools/OpenWarfareRTS.Headless/',
    f'{ENGINE_TESTS}/Fixtures/',
)
NETWORK_INPUTS = (
    'src/OpenWarfareRTS.AI/',
    'src/OpenWarfareRTS.Content/',
    'src/OpenWarfareRTS.Core/',
    'src/OpenWarfareRTS.Gameplay/',
    'src/OpenWarfareRTS.Navigation/',
    'src/OpenWarfareRTS.Network/',
    'libs/DeclarativeContent/',
    'sandbox/Controls/MatchSetupOptions.cs',
    'sandbox/Scenarios/',
    'sandbox/content/test/',
    f'{NETWORK_TESTS}/',
    'tools/OpenWarfareRTS.MatchDirectory/',
    'tools/OpenWarfareRTS.Replay/',
    'tools/network/',
)
COMMON_INPUTS = {
    'Directory.Build.props', 'Directory.Build.targets', 'Directory.Packages.props',
    'global.json', 'NuGet.Config', 'OpenWarfareRTS.sln',
    'tools/dev.sh', 'tools/dev.ps1', 'tools/test_suites.py',
}


def affected_modules(paths):
    modules = set()
    for path in paths:
        if path.endswith('.md'):
            continue
        if path in COMMON_INPUTS:
            return {'navigation', 'network'}
        engine_test = path.removeprefix(f'{ENGINE_TESTS}/')
        if path.startswith(NAVIGATION_INPUTS) or (
            engine_test != path and ('Navigation' in engine_test or engine_test in {
                'LocomotionChecks.cs', 'GlobalUsings.cs', 'Program.cs', 'OpenWarfareRTS.Tests.csproj',
            })
        ):
            modules.add('navigation')
        if path.startswith(NETWORK_INPUTS):
            modules.add('network')
    return modules


def changed_paths(base):
    try:
        repo = subprocess.run(['git', 'rev-parse', '--is-inside-work-tree'], cwd=ROOT,
                              stdout=subprocess.PIPE, stderr=subprocess.DEVNULL)
    except FileNotFoundError:
        repo = None
    if repo is None or repo.stdout.strip() != b'true':
        if base is not None:
            raise ValueError('--base requires a Git working tree')
        print('Git working tree unavailable. Running the main checks.', flush=True)
        return []

    diff = ['git', 'diff', '--name-only', '--no-renames', '-z']
    commands = [
        diff + ['--'],
        diff + ['--cached', '--'],
        ['git', 'ls-files', '--others', '--exclude-standard', '-z'],
    ]
    if base is not None:
        commands.append(diff + [f'{base}...HEAD', '--'])
    return [os.fsdecode(path) for command in commands
            for path in subprocess.check_output(command, cwd=ROOT).split(b'\0') if path]


def run_project(project, *args):
    subprocess.run(['dotnet', 'run', '--project', project, '--no-build', '--no-launch-profile',
                    '--', *args], cwd=ROOT, check=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument('--main', action='store_true', help='main checks only')
    mode.add_argument('--all', action='store_true', help='all .NET checks')
    mode.add_argument('--module', choices=['navigation', 'network'], help='auxiliary checks for one module')
    mode.add_argument('--filter', metavar='TEXT', help='engine checks whose names contain TEXT')
    mode.add_argument('--base', metavar='REF', help='include committed changes since the merge base with REF')
    args = parser.parse_args()

    if args.filter is not None:
        run_project(ENGINE_TESTS, f'--filter={args.filter}')
    elif args.module == 'navigation':
        run_project(ENGINE_TESTS, '--suite=navigation')
    elif args.module == 'network':
        run_project(NETWORK_TESTS, '--suite=integration')
    else:
        modules = {'navigation', 'network'} if args.all else set()
        if not (args.main or args.all):
            modules = affected_modules(changed_paths(args.base))
        print('Main checks. Auxiliary suites: ' + (', '.join(sorted(modules)) or 'none'), flush=True)
        run_project(NETWORK_TESTS, *([] if 'network' in modules else ['--suite=main']))
        run_project('tests/DeclarativeContent.Tests')
        run_project(ENGINE_TESTS, *([] if 'navigation' in modules else ['--suite=main']))


if __name__ == '__main__':
    try:
        main()
    except subprocess.CalledProcessError as error:
        sys.exit(error.returncode)
    except ValueError as error:
        sys.exit(str(error))
