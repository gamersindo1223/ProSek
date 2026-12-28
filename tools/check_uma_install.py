"""Run after CastFixture.BuildUma and BuildWindows. No Uma installation required."""
import re
import shutil
import sqlite3
import subprocess
import sys
import tempfile
from pathlib import Path


viewer = Path(__file__).resolve().parents[1] / "viewer"
parts = viewer / "ProSekViewer/Library/UmaFixture"
player = viewer / "Build/Windows/ProSekViewer.exe"

with tempfile.TemporaryDirectory(prefix="Uma test ") as tmp:
    root = Path(tmp) / "Game_Data/Persistent"
    (root / "master").mkdir(parents=True)
    master = sqlite3.connect(root / "master/master.mdb")
    master.executescript("""
        CREATE TABLE chara_data(id,tail_model_id);
        CREATE TABLE dress_data(id,chara_id,body_type_sub,head_sub_id);
        CREATE TABLE text_data(id,[index],text);
        INSERT INTO chara_data VALUES(1001,1);
        INSERT INTO dress_data VALUES(100101,1001,0,0),(100102,1001,2,0);
        INSERT INTO text_data VALUES(6,1001,'Fixture'),(14,100101,'Outfit');
    """)
    master.close()
    meta = sqlite3.connect(root / "meta")
    meta.execute("CREATE TABLE a(n TEXT PRIMARY KEY,h TEXT,d TEXT)")
    for part, name in [("body", "bdy1001_00"), ("head", "chr1001_00"), ("tail", "tail0001_00")]:
        file = root / "dat" / part[:2] / part
        file.parent.mkdir(parents=True)
        shutil.copyfile(parts / (part + ".bundle"), file)
        meta.execute("INSERT INTO a VALUES(?,?,?)", (f"3d/chara/{part}/{name}/pfb_{name}", part, ""))
    meta.commit()
    meta.close()
    log = Path(tmp) / "test.log"
    standalone = parts.parent / "CastFixture/fixture.bundle"
    dresses = ["100101", "", "100101", "100101", "100101"]
    count = len(dresses) - 1
    result = subprocess.run([player, "-batchmode", "--preview", "41", "--preview-times", "24.28", "--check-cast",
                             "--cast-model", f";{standalone}", "--uma-data", tmp, "--uma-dress", ";".join(dresses),
                             "-logFile", log], timeout=120)
    text = log.read_text(encoding="utf-8", errors="replace")
    for marker in re.findall(r"Uma: \d+/\d+ outfits cached|\w+Exception\b|original kept|skins=\d+ bound=\d+ textured=\d+ nativeFaceHidden=\w+|vowels=\d+ blinkBones=\d+ neutral=\w+", text):
        print(marker)
    result.check_returncode()
    assert "doesn't have a texture property" not in text and text.count("Uma: 1/2 outfits cached") == 1
    assert "fixture.bundle" in text, "standalone slot overwritten"
    assert text.count("skins=3 bound=3 textured=3 nativeFaceHidden=True") == count, "split skin binding"
    assert text.count("vowels=5 blinkBones=2 neutral=True") == count, "mouth or eyelid binding"
    moving = set(re.findall(r"sample (\S+) .* movingSprings=3\b", text))
    assert len(moving) == count, "expected moving hair, tail and cloth on every rig"
    subprocess.run([sys.executable, "-I", Path(__file__).with_name("check_cast.py"), log, "--expected", str(len(dresses))], check=True)
