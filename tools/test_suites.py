"""Build and run the selected .NET checks."""
import argparse
import os
from pathlib import Path
import subprocess
import sys
from time import perf_counter

ROOT = Path(__file__).resolve().parent.parent
SOLUTION = 'OpenWarfareRTS.sln'
ENGINE_TESTS = 'tests/OpenWarfareRTS.Tests'
NETWORK_TESTS = 'tests/OpenWarfareRTS.Network.Tests'
MATCH_DIRECTORY = 'tools/OpenWarfareRTS.MatchDirectory'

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
    'src/OpenWarfareRTS.Samples/',
    'sandbox/Scenarios/NavigationScenario.cs',
    'sandbox/Scenarios/ReliefNavigationScenario.cs',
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
    'src/OpenWarfareRTS.Game.Network/',
    'src/OpenWarfareRTS.Samples/',
    'src/OpenWarfareRTS.Game/',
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
        if path.startswith(NAVIGATION_INPUTS) or (path.startswith('sandbox3d/') and path.endswith('.yaml')) or (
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


def build(target):
    print(f'Building {target}', flush=True)
    options = ['--disable-build-servers', '-m:1', '--verbosity', 'quiet']
    command = ['dotnet', 'build', target, '--configuration', 'Debug', *options,
               '-p:UseSharedCompilation=false', '-clp:NoSummary']
    if source := os.environ.get('OPENRTS_NUGET_SOURCE'):
        subprocess.run(['dotnet', 'restore', target, *options, '--source', source], cwd=ROOT, check=True)
        command.append('--no-restore')
    subprocess.run(command, cwd=ROOT, check=True)


def run_project(project, *args, verbose):
    command = ['dotnet', 'run', '--project', project, '--no-build', '--no-launch-profile',
               '--', *args]
    started = perf_counter()
    with subprocess.Popen(command, cwd=ROOT, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                          encoding='utf-8', errors='replace') as process:
        for line in process.stdout:
            if verbose or not line.startswith('PASS '):
                print(line, end='', flush=True)
        code = process.wait()
    print(f'{project}: {perf_counter() - started:.2f} s', flush=True)
    if code:
        raise subprocess.CalledProcessError(code, command)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument('--main', action='store_true', help='main checks only')
    mode.add_argument('--all', action='store_true', help='all .NET checks')
    mode.add_argument('--module', choices=['navigation', 'network'], help='auxiliary checks for one module')
    mode.add_argument('--filter', metavar='TEXT', help='engine checks whose names contain TEXT')
    mode.add_argument('--base', metavar='REF', help='include committed changes since the merge base with REF')
    parser.add_argument('--verbose', action='store_true', help='show the name of each passed check')
    args = parser.parse_args()

    if args.filter is not None:
        if not args.filter.strip():
            parser.error('--filter requires non-blank text')
        build(ENGINE_TESTS)
        run_project(ENGINE_TESTS, f'--filter={args.filter}', verbose=args.verbose)
    elif args.module == 'navigation':
        build(ENGINE_TESTS)
        run_project(ENGINE_TESTS, '--suite=navigation', verbose=args.verbose)
    elif args.module == 'network':
        build(NETWORK_TESTS)
        build(MATCH_DIRECTORY)
        run_project(NETWORK_TESTS, '--suite=integration', verbose=args.verbose)
    else:
        modules = {'navigation', 'network'} if args.all else set()
        if not (args.main or args.all):
            modules = affected_modules(changed_paths(args.base))
        print('Main checks. Auxiliary suites: ' + (', '.join(sorted(modules)) or 'none'), flush=True)
        build(SOLUTION)
        run_project(NETWORK_TESTS, *([] if 'network' in modules else ['--suite=main']), verbose=args.verbose)
        run_project('tests/DeclarativeContent.Tests', verbose=args.verbose)
        run_project(ENGINE_TESTS, *([] if 'navigation' in modules else ['--suite=main']), verbose=args.verbose)


if __name__ == '__main__':
    try:
        main()
    except subprocess.CalledProcessError as error:
        sys.exit(error.returncode)
    except ValueError as error:
        sys.exit(str(error))
