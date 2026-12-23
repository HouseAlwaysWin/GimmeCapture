"""Writes the licence texts the releases carry (licenses/*.txt) from each component's own sources.

    python scripts/collect-licenses.py packages    after a NuGet or .NET update (restore first)
    python scripts/collect-licenses.py ffmpeg      after FFmpeg moves to another build: set FFMPEG_* below first
    python scripts/collect-licenses.py fonts

packages.txt  every NuGet package the lock file resolves (LicenseFilesTests holds the two together), and .NET itself
ffmpeg.txt    FFmpeg and what its build links in, each at the revision the build scripts pin, and the Rust crates
              rav1e and librsvg bring
fonts.txt     the fonts

Nothing is written unless every component gave its text. Needs git and the network; what it fetches is kept under
artifacts/licenses, so a second run is quick.
"""
import io
import json
import os
import re
import subprocess
import sys
import tarfile
import threading
import urllib.request
from collections import defaultdict
from concurrent.futures import ThreadPoolExecutor

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
CACHE = os.path.join(ROOT, "artifacts", "licenses")
OUT = os.path.join(ROOT, "licenses")

# The build scripts/ensure-ffmpeg-libs.ps1 pins, as .github/workflows/ffmpeg.yml made it: FFmpeg's tag, and BtbN's build
# scripts at the commit its images were built from.
FFMPEG_BUILD = "ffmpeg-n8.1.4-20261223"
FFMPEG_TAG = "n8.1.4"
BTBN = ("https://github.com/FFmpeg-Builds/FFmpeg-Builds.git", "162691525a439dbec17f5d01a8d241f134b7516d")
# Scripts whose library is not in it: DVD support, which that workflow leaves out, and what BtbN keeps for its nonfree
# builds or a later FFmpeg.
NOT_BUILT = ("50-dvd/", "50-fdk-aac.sh", "50-libcurl/", "50-whisper.sh", "50-zvbi.sh")
# 50-ffnvcodec.sh names the NVIDIA headers three times, each for other versions of FFmpeg; 8.0 and 8.1 take the second.
NVIDIA_HEADERS = "2"
# The submodules that are compiled in; the others are tests, or code generators.
SUBMODULES = {"zimg": ["graphengine"], "glib": ["subprojects/gvdb"], "mbedtls": ["tf-psa-crypto"],
              "libjxl": ["third_party/highway", "third_party/skcms"],
              "libplacebo": ["3rdparty/fast_float", "3rdparty/glad"]}
# Licences kept somewhere the search below does not look.
ELSEWHERE = {"freetype": ["docs/FTL.TXT"], "libglvnd": ["README.md"], "AviSynthPlus": ["distrib/gpl.txt"],
             "dav1d": ["doc/PATENTS"], "nv-codec-headers": ["include/ffnvcodec/nvEncodeAPI.h"]}

LICENCE = re.compile(r"(^|/)(licen[cs]es?|copying|copyright|notice|patents|unlicense)([._-][^/]*)?$|(^|/)licen[cs]es/", re.I)
NOT_COMPILED = re.compile(r"(^|/)(tests?|[a-z]*-tests|docs?|examples?|demos?|contrib|debian|packaging|cmake|perf|utils?|tools?|xcode"
                          r"(-ios)?|build-aux|result|googletest|astyle|wx|modules|libmangle|gendef|plugins|[a-z-]*-bench)(/|$)", re.I)
CODE = re.compile(r"\.(cfg|sh|pm|texi|py|c|cc|cpp|rst)$|license-check|LICENSE_PLEASE_READ|license_template|notestdata", re.I)


def git(folder, *args):
    done = subprocess.run(["git", "-C", folder, *args], capture_output=True, timeout=180,
                          env={**os.environ, "GIT_TERMINAL_PROMPT": "0"})
    if done.returncode:
        raise RuntimeError(f"git {' '.join(args)}: {done.stderr.decode(errors='replace')[-300:]}")
    return done.stdout


def text_of(data):
    for encoding in ("utf-8-sig", "latin-1"):
        try:
            return "\n".join(line.rstrip() for line in data.decode(encoding).replace("\f", "").splitlines()).strip("\n")
        except UnicodeDecodeError:
            pass


class Repository:
    """One commit of a git repository, without its files until one is asked for."""

    # A dozen packages come from one commit of one repository: the first to ask fetches it, the others wait for that.
    locks = defaultdict(threading.Lock)

    def __init__(self, url, revision):
        self.url, self.revision = url, revision
        self.folder = os.path.join(CACHE, "git", re.sub(r"\W+", "_", url.split("://")[-1]) + "_" + revision[:12])
        with Repository.locks[self.folder]:
            if not os.path.exists(os.path.join(self.folder, "fetched")):
                os.makedirs(self.folder, exist_ok=True)
                git(self.folder, "init", "-q", "--template=")
                for key, value in (("url", url), ("promisor", "true"), ("partialclonefilter", "blob:none")):
                    git(self.folder, "config", "remote.origin." + key, value)
                what = revision if re.fullmatch("[0-9a-f]{40}", revision) else "refs/tags/" + revision
                git(self.folder, "fetch", "-q", "--depth=1", "--filter=blob:none", "origin", what)
                open(os.path.join(self.folder, "fetched"), "w").close()

    def files(self):
        return git(self.folder, "ls-tree", "-r", "--name-only", "FETCH_HEAD").decode("utf-8", "replace").splitlines()

    def read(self, path):
        for attempt in range(3):  # each file is fetched as it is read, and a server now and then hangs up
            try:
                return text_of(git(self.folder, "show", "FETCH_HEAD:" + path))
            except RuntimeError:
                if attempt == 2:
                    raise

    def submodule(self, path):
        modules = self.read(".gitmodules")
        section = next(s for s in modules.split("[submodule") if re.search(rf"path\s*=\s*{re.escape(path)}\s*$", s, re.M))
        url = re.search(r"url\s*=\s*(\S+)", section).group(1)
        if url.startswith("../../"):
            url = self.url.rsplit("/", 2)[0] + "/" + url[6:]
        return url, git(self.folder, "ls-tree", "FETCH_HEAD", path).decode().split()[2]

    def licences(self, name="", root_only=False):
        paths = [p for p in self.files() if LICENCE.search(p) and not NOT_COMPILED.search(os.path.dirname(p)) and not CODE.search(p)]
        if root_only:
            paths = [p for p in paths if "/" not in p]
        found = [(p, self.read(p)) for p in paths + ELSEWHERE.get(name, [])]
        # A header's own licence is the comment at its top.
        return [(p, re.match(r"/\*.*?\*/", t, re.S).group(0) if p.endswith(".h") else t) for p, t in found]


def download(url, name=None):
    path = os.path.join(CACHE, "files", name or re.sub(r"\W+", "_", url))
    if not os.path.exists(path):
        os.makedirs(os.path.dirname(path), exist_ok=True)
        request = urllib.request.Request(url, headers={"User-Agent": "license-collector"})
        if "svn.xvid.org" in url:
            request.add_header("Authorization", "Basic YW5vbnltb3VzOg==")  # "anonymous", no password: how Xvid opens it to all
        with urllib.request.urlopen(request, timeout=60) as answer:
            data = answer.read()
        with open(path, "wb") as f:
            f.write(data)
    with open(path, "rb") as f:
        return f.read()


def all_of(function, items):
    """Runs them a dozen at a time, and says every one that failed rather than the first."""
    def attempt(item):
        try:
            return function(item), None
        except Exception as error:
            return None, f"{item}: {error}"

    with ThreadPoolExecutor(12) as pool:
        results = list(pool.map(attempt, items))
    failed = [error for _, error in results if error]
    if failed:
        raise SystemExit("\n".join(failed) + "\nNothing written.")
    return [value for value, _ in results]


def write(name, heading, components):
    """components: (title, origin, [(file name, text)]). A text more than one component has is printed once, at the end."""
    missing = [title for title, _, texts in components if not texts]
    if missing:
        raise SystemExit(f"{name}: no licence text for {', '.join(missing)}. Nothing written.")

    def key(text):
        return re.sub(r"\W+", "", text).lower()

    count, shared = {}, {}
    for _, _, texts in components:
        for k in {key(t) for _, t in texts}:
            count[k] = count.get(k, 0) + 1
    line, body = "=" * 100, []
    for title, origin, texts in components:
        body.append(f"{line}\n{title}\n{origin}\n{line}\n")
        done = set()
        for file, text in texts:
            k = key(text)
            if k in done:
                continue
            done.add(k)
            if count[k] > 1 and len(text) > 600:
                number, _ = shared.setdefault(k, (len(shared) + 1, text))
                body.append(f"[{file}]  {' '.join(text.split())[:70]}...  See shared text {number} at the end of this file.\n")
            else:
                body.append(f"[{file}]\n\n{text}\n" if len(texts) > 1 else text + "\n")
    for number, text in shared.values():
        body.append(f"{line}\nShared text {number}\n{line}\n\n{text}\n")
    contents = "\n".join("  " + title for title, _, _ in components)
    os.makedirs(OUT, exist_ok=True)
    path = os.path.join(OUT, name)
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        f.write(f"{heading}\n\nWritten by scripts/collect-licenses.py from each component's own files.\n\nContents\n\n{contents}\n\n"
                + "\n".join(body))
    print(f"{path}: {len(components)} components, {len(shared)} shared texts, {os.path.getsize(path) // 1024} KB")


def crate(item):
    name, version = item
    data = download(f"https://static.crates.io/crates/{name}/{name}-{version}.crate")
    with tarfile.open(fileobj=io.BytesIO(data), mode="r:gz") as archive:
        found = [(m.name.split("/", 1)[1], archive.extractfile(m).read()) for m in archive.getmembers()
                 if m.isfile() and m.name.count("/") == 1 and LICENCE.search(m.name.split("/", 1)[1])]
        manifest = text_of(archive.extractfile(f"{name}-{version}/Cargo.toml").read())
    licence = re.search(r'^license\s*=\s*"([^"]+)"', manifest, re.M)
    licence = licence.group(1) if licence else "see its licence file"
    texts = [(n, text_of(d)) for n, d in found]
    # "MIT OR Apache-2.0" leaves the choice to whoever passes the crate on; the MIT file is the one with a name in it.
    if re.search(r"\bOR\b|/", licence) and "AND" not in licence:
        mit = [x for x in texts if re.search("mit", x[0], re.I)]
        texts = mit or texts
    if not texts:  # some crates leave the file out of the package: their authors and the licence they name
        authors = re.search(r"^authors\s*=\s*\[(.*?)\]", manifest, re.M | re.S)
        authors = " ".join(re.findall(r'"([^"]+)"', authors.group(1))) if authors else f"the {name} authors"
        texts = [("Cargo.toml", f"License: {licence}\nAuthors: {authors}\n(The published crate has no licence file.)")]
    return f"{name} {version} (Rust crate, {licence})", f"https://crates.io/crates/{name}/{version}", texts


def ffmpeg():
    scripts, items = Repository(*BTBN), []
    for path in scripts.files():
        if not path.startswith("scripts.d/") or not path.endswith(".sh") or path[10:].startswith(NOT_BUILT):
            continue
        source = scripts.read(path)
        enabled = source.split("ffbuild_enabled()", 1)[-1].split("\n}", 1)[0]
        for number, url in re.findall(r'^SCRIPT_REPO(\d*)="([^"]+)"', source, re.M):
            if path.endswith("50-ffnvcodec.sh") and number != NVIDIA_HEADERS:
                continue
            revision = re.search(rf'^SCRIPT_COMMIT{number}="([^"]+)"', source, re.M)
            if revision:
                name = re.sub(r".*/|\.git$", "", url.rstrip("/"))
                if name == "code":  # SourceForge calls every repository that
                    name = url.split("/")[-2]
                system = " (Windows build)" if "mingw" in name else " (Linux build)" if re.search(r"TARGET [!=]= linux\*", enabled) else ""
                items.append((name, url, revision.group(1), system))
    # One entry per library: the NVIDIA headers and FreeType are named by more than one script.
    items = list({name: (name, url, revision, system) for name, url, revision, system in items}.values())

    def one(item):
        name, url, revision, system = item
        repository = Repository(url, revision)
        result = [(f"{name}{system}", f"{url}  {revision}", repository.licences(name))]
        for path in SUBMODULES.get(name, []):
            sub = repository.submodule(path)
            result.append((f"{os.path.basename(path)} (in {name})", "  ".join(sub), Repository(*sub).licences()))
        if name == "shaderc":
            deps = repository.read("DEPS")
            for dep, url in (("glslang", "KhronosGroup/glslang"), ("spirv_tools", "KhronosGroup/SPIRV-Tools")):
                sub = (f"https://github.com/{url}.git", re.search(rf"'{dep}_revision': '(\w+)'", deps).group(1))
                result.append((f"{url.split('/')[1]} (in shaderc)", "  ".join(sub), Repository(*sub).licences()))
        return result

    components = [c for part in all_of(one, items) for c in part]
    components += [
        ("lame", "https://svn.code.sf.net/p/lame/svn/trunk/lame",
         [("COPYING", text_of(download("https://svn.code.sf.net/p/lame/svn/trunk/lame/COPYING")))]),
        ("xvidcore", "https://svn.xvid.org/trunk/xvidcore",
         [("LICENSE", text_of(download("https://svn.xvid.org/trunk/xvidcore/LICENSE")))]),
        ("GCC run-time libraries (libgcc, libstdc++, libgomp)", "https://gcc.gnu.org/",
         [(f, text_of(download("https://raw.githubusercontent.com/gcc-mirror/gcc/releases/gcc-15/" + f))) for f in ("COPYING.RUNTIME", "COPYING3")]),
        ("Rust standard library (in rav1e and librsvg)", "https://github.com/rust-lang/rust",
         [(f, text_of(download("https://raw.githubusercontent.com/rust-lang/rust/stable/" + f))) for f in ("COPYRIGHT", "LICENSE-MIT")]),
    ]
    components.sort(key=lambda c: c[0].lower())
    source = Repository("https://github.com/FFmpeg/FFmpeg.git", FFMPEG_TAG)
    names = [f for f in source.files() if re.match(r"(COPYING|LICENSE)[^/]*$", f)]
    components.insert(0, (f"FFmpeg {FFMPEG_TAG}", f"{source.url}  {FFMPEG_TAG}\nBuild {FFMPEG_BUILD}, with the scripts of {BTBN[0]}  {BTBN[1]}",
                          [(f, source.read(f)) for f in names]))

    crates = set()
    for name, url, revision, _ in items:
        if name in ("rav1e", "librsvg"):
            lock = Repository(url, revision).read("Cargo.lock")
            crates |= set(re.findall(r'name = "([^"]+)"\nversion = "([^"]+)"\nsource = "registry', lock))
    components += all_of(crate, sorted(crates))
    write("ffmpeg.txt", "Licences of FFmpeg and the libraries linked into the ffmpeg-lib files\n\n"
          "The build as a whole is under the GNU General Public License, version 3. The Rust crates are everything the lock\n"
          "files of rav1e and librsvg name, which is more than what ends up in the build.", components)


def packages():
    cache = os.environ.get("NUGET_PACKAGES") or os.path.join(os.path.expanduser("~"), ".nuget", "packages")
    resolved = {}
    for project in ("GimmeCapture", "GimmeCapture.Fonts"):
        path = os.path.join(ROOT, "src", project, "packages.lock.json")
        if os.path.exists(path):
            with open(path, encoding="utf-8") as f:
                for framework in json.load(f)["dependencies"].values():
                    resolved.update({(n, d["resolved"]): 1 for n, d in framework.items() if d.get("type") != "Project"})

    def one(item):
        name, version = item
        folder = os.path.join(cache, name.lower(), version.lower())
        spec = next(f for f in os.listdir(folder) if f.endswith(".nuspec"))
        with open(os.path.join(folder, spec), "rb") as f:
            nuspec = text_of(f.read())
        texts = []
        for file in sorted(os.listdir(folder)):
            path = os.path.join(folder, file)
            if re.match(r"(licen[cs]e|notice|third.?party.?notices)([._-].*)?$", file, re.I) and os.path.isfile(path):
                with open(path, "rb") as f:
                    texts.append((file, text_of(f.read())))
        expression = re.search(r'<license type="expression">([^<]+)', nuspec)
        source = re.search(r'<repository [^>]*url="([^"]+)"', nuspec)
        commit = re.search(r'<repository [^>]*commit="([0-9a-f]{40})"', nuspec)
        holder = re.search(r"<copyright>([^<]+)", nuspec) or re.search(r"<authors>([^<]+)", nuspec)
        origin = f"https://www.nuget.org/packages/{name}/{version}"
        if not any(re.match("licen", f, re.I) for f, _ in texts) and source and commit:  # the file is in its repository
            url = source.group(1).rstrip("/").removesuffix(".git") + ".git"
            texts += Repository(url, commit.group(1)).licences(root_only=True)
            origin += f"\n{url}  {commit.group(1)}"
        if name == "LLamaSharp.Backend.Cpu":  # llama.cpp's own libraries, and nothing in the package says so but its name
            texts.append(("LICENSE", text_of(download("https://raw.githubusercontent.com/ggml-org/llama.cpp/master/LICENSE"))))
            origin += "\nhttps://github.com/ggml-org/llama.cpp"
        return source and source.group(1).rstrip("/"), f"{name} {version} ({expression.group(1) if expression else 'its own file'})", \
               f"{holder.group(1).strip()}\n{origin}", texts

    found = all_of(one, sorted(resolved, key=lambda x: x[0].lower()))
    # NAudio's parts name its repository but not the commit; the file is in the NAudio package itself.
    by_repository = {repository: texts for repository, _, _, texts in found if repository and texts}
    components = [(title, origin, texts or by_repository.get(repository, [])) for repository, title, origin, texts in found]
    for pack in ("microsoft.netcore.app.runtime.win-x64", "microsoft.netcore.app.runtime.linux-x64",
                 "microsoft.windowsdesktop.app.runtime.win-x64"):
        folder = os.path.join(cache, pack)
        version = max((v for v in os.listdir(folder) if re.fullmatch(r"10\.\d+\.\d+", v)), key=lambda v: [int(n) for n in v.split(".")])
        texts = []
        for file in sorted(os.listdir(os.path.join(folder, version))):
            if re.match(r"(licen[cs]e|third.?party.?notices)", file, re.I):
                with open(os.path.join(folder, version, file), "rb") as f:
                    texts.append((file, text_of(f.read())))
        components.append((f".NET 10: {pack}", "https://github.com/dotnet/dotnet", texts))
    write("packages.txt", "Licences of .NET and the NuGet packages in GimmeCapture", components)


def fonts():
    folder, components = os.path.join(ROOT, "src", "GimmeCapture", "Assets", "Fonts"), []
    for name in ("Cinzel", "Noto_Serif_TC", "Noto_Serif_JP"):
        with open(os.path.join(folder, name, "OFL.txt"), "rb") as f:
            components.append((name.replace("_", " "), "https://fonts.google.com/specimen/" + name.replace("_", "+"), [("OFL.txt", text_of(f.read()))]))
    components.append(("Inter (in Avalonia.Fonts.Inter)", "https://github.com/rsms/inter",
                       [("LICENSE.txt", text_of(download("https://raw.githubusercontent.com/rsms/inter/master/LICENSE.txt")))]))
    write("fonts.txt", "Licences of the fonts in GimmeCapture", components)


if __name__ == "__main__":
    parts = {"packages": packages, "ffmpeg": ffmpeg, "fonts": fonts}
    if len(sys.argv) < 2 or any(a not in parts for a in sys.argv[1:]):
        raise SystemExit(__doc__)
    for argument in sys.argv[1:]:
        parts[argument]()
