"""在 Xcode 主机上构建 iOS 设备、模拟器和 macOS 的匹配绑定及静态库。"""
import os
import json
from pathlib import Path
import platform
import plistlib
import re
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
APPLE = ROOT / 'clients/apple'
CARGO = ROOT / 'build/rust'
# The default toolchain on GitHub's macOS-15 image is Xcode 16.4. Prefer an
# installed Xcode 26 toolchain so the Liquid Glass APIs are available at
# compile time; older toolchains still get the material fallback in the app.
_developers = [p for p in sorted(Path('/Applications').glob('Xcode_26*.app/Contents/Developer')) if p.is_dir()]
if _developers:
    os.environ.setdefault('DEVELOPER_DIR', str(_developers[-1]))
SLICES = {
    'iphoneos': ('aarch64-apple-ios',),
}


def run(*args, env=None, cwd=ROOT):
    subprocess.run(args, cwd=cwd, env=env, check=True)


def apple_identity():
    version = re.search(r'^version:\s*(\d+\.\d+\.\d+)\+(\d+)\s*$', (ROOT / 'pubspec.yaml').read_text(encoding='utf8'), re.M)
    if not version:
        raise ValueError('缺少应用版本和构建号')
    return f'MARKETING_VERSION = {version[1]}\nCURRENT_PROJECT_VERSION = {version[2]}\n'


def source_resources(destination):
    directory = ROOT / 'assets/sources'
    destination.mkdir(parents=True)
    index = directory / 'index.json'
    names = [row['file'] for row in json.loads(index.read_bytes())['sources']]
    if len(set(names)) != len(names) or not all(re.fullmatch(r'[\w-]+\.js', name, re.ASCII) for name in names):
        raise ValueError('内置站点清单含无效文件名')
    for name in [index.name, *names]:
        shutil.copyfile(directory / name, destination / name)
    for pack in sorted((ROOT / 'assets/tag_translations').glob('*/*.json')):
        target = destination / 'tag_translations' / pack.parent.name / pack.name
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(pack, target)
    terms = destination / 'worldbook_terms'
    terms.mkdir()
    for locale in ('ar','en','es','ja','ko','ru','zh-Hans','zh-Hant'):
        shutil.copyfile(ROOT / 'assets/worldbook_terms' / (locale + '.json'), terms / (locale + '.json'))
    run('node', 'clients/web/scripts/build-polyfills.mjs', destination / 'park_polyfills.js')


def verify_resources(resources, bundled):
    files = {path.relative_to(resources) for path in resources.rglob('*') if path.is_file()}
    if not bundled.is_dir() or files != {path.relative_to(bundled) for path in bundled.rglob('*') if path.is_file()}:
        raise ValueError('应用产物内置资源清单与原件不一致')
    for name in files:
        if (bundled / name).read_bytes() != (resources / name).read_bytes():
            raise ValueError(f'应用产物内置资源内容不一致：{name}')


def build(stage):
    common = dict(os.environ, CARGO_TARGET_DIR=str(CARGO), IPHONEOS_DEPLOYMENT_TARGET='15.0',
                  MACOSX_DEPLOYMENT_TARGET='12.0')
    bindings = stage / 'bindings'
    headers = stage / 'headers'
    headers.mkdir()
    framework_inputs = []
    for sdk, targets in SLICES.items():
        sysroot = subprocess.check_output(['xcrun', '--sdk', sdk, '--show-sdk-path'], text=True).strip()
        libraries = []
        for target in targets:
            env = dict(common, SDKROOT=sysroot)
            run('cargo', 'build', '--locked', '--release', '-p', 'park-ffi', '--target', target, env=env)
            output = CARGO / target / 'release'
            libraries.append(output / 'libpark_ffi.a')
            generated = stage / target
            run('cargo', 'run', '--locked', '-p', 'park-bindgen', '--', 'generate',
                output / 'libpark_ffi.dylib', '--language', 'swift', '--out-dir', generated,
                '--no-format', env=common)
            if not bindings.exists():
                shutil.copytree(generated, bindings)
                shutil.copyfile(bindings / 'park_ffiFFI.h', headers / 'park_ffiFFI.h')
                shutil.copyfile(bindings / 'park_ffiFFI.modulemap', headers / 'module.modulemap')
            else:
                for path in bindings.iterdir():
                    if path.read_bytes() != (generated / path.name).read_bytes():
                        raise RuntimeError('不同目标的绑定元数据不一致')
        fat = stage / sdk / 'libpark_ffi.a'
        fat.parent.mkdir()
        run('xcrun', 'lipo', '-create', *libraries, '-output', fat)
        framework_inputs += ['-library', fat, '-headers', headers]
    package = stage / 'ParkCore'
    package.mkdir()
    shutil.copyfile(APPLE / 'Package.swift', package / 'Package.swift')
    shutil.copytree(APPLE / 'Sources', package / 'Sources', ignore=shutil.ignore_patterns('park_ffi.swift'))
    swift = package / 'Sources/ParkCore/park_ffi.swift'
    shutil.copyfile(bindings / 'park_ffi.swift', swift)
    (package / 'Generated').mkdir()
    resources = package / 'Generated/ParkSources'
    source_resources(resources)
    version_file = package / 'Generated/BuildVersion.xcconfig'
    version_file.write_text(apple_identity(), encoding='utf8', newline='\n')
    shutil.copytree(APPLE / 'App', package / 'App')
    shutil.copytree(APPLE / 'Park.xcodeproj', package / 'Park.xcodeproj', ignore=shutil.ignore_patterns('xcuserdata'))
    shutil.copyfile(APPLE / 'Park.xcconfig', package / 'Park.xcconfig')
    output = package / 'Generated/park_ffiFFI.xcframework'
    run('xcodebuild', '-create-xcframework', *framework_inputs, '-output', output)
    # Personal iOS-only build: generate the device slice and let
    # package_apple.sh's Release build be the authoritative compilation pass.
    # Upstream also builds simulator/macOS debug slices here, which triples
    # the cost; those targets are not part of this fork's deliverable.
    (APPLE / 'Generated').mkdir(exist_ok=True)
    previous = []
    installed = []
    try:
        for candidate in (output, swift, version_file, resources):
            destination = APPLE / candidate.relative_to(package)
            if destination.exists():
                backup = stage / ('previous-' + candidate.name)
                destination.rename(backup)
                previous.append((backup, destination))
            candidate.rename(destination)
            installed.append((destination, candidate))
    except OSError:
        for destination, candidate in reversed(installed):
            destination.rename(candidate)
        for backup, destination in reversed(previous):
            backup.rename(destination)
        raise


if __name__ == '__main__':
    if platform.system() != 'Darwin':
        raise SystemExit('Apple 目标需要安装 Xcode 的 macOS 主机')
    (ROOT / 'build').mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=ROOT / 'build') as temp:
        build(Path(temp))
