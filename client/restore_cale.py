"""Restore the pinned MIT Cale resources for a clean build. O(total source bytes)."""
import gzip
import hashlib
import json
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from urllib.request import urlopen

REVISION = "a2c0a5f1e4fbc1ad5eaf836d8ae57fe6aa14ee4d"
ROOT = f"https://raw.githubusercontent.com/ParkingSoman/Cale_Experimentation/{REVISION}"
TARGET = Path(__file__).with_name("CaleSources.json.gz")
MAX_BYTES = 256 * 1024
CHECKSUMS = {
    "LICENSE": "2df7eb2dc20da5686d31bd62ca6a15cc11a14d2278836e7f81bc1dbb58fad30a",
    "README.md": "64c47b1744dff1f8787901de7ab7c049bbfb0d5db761dfdcef896b8d19adfce5",
    "labs/README.md": "9947a8114492c62f1f365d6eaacda14edfb4fa2c7b7f2a90d79e1b060f21aab6",
    "labs/decomposition/hyperlab/smorgasbord/README.md": "2bb7c8b455e65bb8725e2046282db14b44024426ff88a44115ffbc727d9ace7c",
    "labs/decomposition/hyperlab/smorgasbord/__init__.py": "87f6f205d2c3b99fd76cf7fecd0930b0b8e5904f1e423b6d37458790875af22c",
    "labs/decomposition/hyperlab/smorgasbord/algebra.py": "a9f757b033bad0b3f805b47b4600c57146f450477deb6583856fe1ebaf3109b7",
    "labs/decomposition/hyperlab/smorgasbord/atlas_viewer.py": "27dd9c073056cc3bbba3938a3a2c9fdf0b28b7bca8ef2ac0b11f166a87a916ec",
    "labs/decomposition/hyperlab/smorgasbord/audit.py": "21d3066fbad2e16bd7ee451c9a08a110f11e5efe22a9b4c333d124a3d1d1bdc6",
    "labs/decomposition/hyperlab/smorgasbord/batch_runner.py": "60d3fe2a3d55dc7173e526ebed6a1148611fc141e5d255e3404789e84645cb33",
    "labs/decomposition/hyperlab/smorgasbord/builder.py": "0f6794778d2bd16dc4329881e02991904990e7f161f68580144d3aadd2e25a4e",
    "labs/decomposition/hyperlab/smorgasbord/carve.py": "80bd839a8c03e25f89adc645b456976306561267d5de132568698ad7c59ef0f7",
    "labs/decomposition/hyperlab/smorgasbord/donors_catalog.py": "6223f27efc1cea3aa2b950be7c91c4d1a0a6668b52b5a95fdef1741581821750",
    "labs/decomposition/hyperlab/smorgasbord/eval_suites.py": "4b7aa0ec04d7f0fb8ca3c807b0980fa471cd7c6c0959abb201a1ab00d1f029e4",
    "labs/decomposition/hyperlab/smorgasbord/jev_eval.py": "e973b1ba8378bba4d84f71d5af700956523a374afc02501883e1f7dc9fb931cd",
    "labs/decomposition/hyperlab/smorgasbord/make_specs.py": "c8b199ca809254edb4a15cff06b43e6ab7662e0c7e24bda05e3b76d83d7bc790",
    "labs/decomposition/hyperlab/smorgasbord/math_gpull_experiment.py": "81274189af6b6f5c1c5cd8150dfda9329781913d8daefc2f2da2ab053628b910",
    "labs/decomposition/hyperlab/smorgasbord/run.py": "af3de35d15ff84efcfdd1c07bbd35f564ff290877fa6672fb9c39a17e240241f",
    "labs/decomposition/hyperlab/smorgasbord/scoring.py": "0c81427a3d35ac6f9861a0263dbfff66f931701a4ba6f79f20a4e316d6793cf0",
    "labs/decomposition/hyperlab/smorgasbord/specs/wave1_jev.json": "c7b4458f8eef6b28ccd4f1b84cc47639273440864da3f520a5da54db3949e96a",
    "labs/decomposition/hyperlab/smorgasbord/specs/wave1b_jev_v2.json": "2c2dbac2ed4217def6f4373d648d98aaaa17506885c8fb8df52822e5b3e400c5",
    "labs/decomposition/hyperlab/smorgasbord/specs/wave2a_6b.json": "43e2a667e8962f166e7c47d5e5d3cd6dca14e49eb94fa20845712d1b63af4d4f",
    "labs/decomposition/hyperlab/smorgasbord/specs/wave2b_6b.json": "290e1ab579e1c1bedf6c8d9c3c9874853b771ec427d8793470c5d76f139573ec",
    "labs/decomposition/hyperlab/smorgasbord/specs/wave2c_6b.json": "9055f27087a7e7c58a89360acdfc231068b1cf84d2d00893f93ceb8646f37f48",
    "labs/decomposition/hyperlab/smorgasbord/specs/wave3a_accordion.json": "9c493306a7e0c89e2d4f38c68a4d3bc79f6aead954ff8f4d4d26599e7e7f9fb6",
    "labs/decomposition/hyperlab/smorgasbord/specs/wave3b_stretch_showdown.json": "528f9f8d313b3ca178c73860f366459bbc9862e6532b79e3620ac839379602ea",
    "labs/decomposition/hyperlab/smorgasbord/specs/wave4a_trace_scaling.json": "f1841edaea6be3c808da2c7d30d012a1d1f960a111b1cdbf0505ba0ecf780380",
    "labs/decomposition/hyperlab/smorgasbord/specs/wave4b_distill_core.json": "1599b6af09c619474dd53404ef11a927034a6ecdcf8ea600fb39b0102892205f",
    "labs/decomposition/hyperlab/smorgasbord/specs/wave5_algebra.json": "2bbcb52d27c44693e3b32ac9b77ed08033299428cd41cdfd85386b84b131daca",
    "labs/decomposition/hyperlab/smorgasbord/test_smorgasbord.py": "f6775144219c85430d06b21d5f615a3854a0c35c8953c5a5cd873bcc2e0e0c67",
    "prototypes/CARVE_YOUR_OWN.md": "9c6d96d6d21a87037d4e022bf6193992045183577f01e42deb6e6c8495dd1e5a",
    "prototypes/README.md": "702cb3ea27b0089e8c8112c003ce718978cf55f54520f017fb43db8a359aa8ca",
    "prototypes/examples/custom_micro_jev_example.json": "4967c351ddbe28fee53b0831408bc9761e64efa6ee8939e047d076f393159806",
    "prototypes/examples/custom_specialist_example.json": "8bfff85338cc505fb704aa02058219f36e1587572c20e69246977463148fde25",
    "prototypes/micro-jev-99.5pct/README.md": "21b338bf03669d619cc6af198cdefd6147e0b7c6a88805ffe20615f005c351c0",
    "prototypes/micro-jev-99.5pct/recipes.json": "628261658b2240e8d7b8241fb4a1e782153aca4d287c6ab6e8b4cbc79318efb7",
    "prototypes/qwen4-3b-reasoning-core/README.md": "ed6e3f619e569561e5c82506bd834d704a7af01fa235ceda367c24c610b57c7d",
    "prototypes/qwen4-5.9b-reasoning-core/README.md": "1278b3ea66c55dfa3d9d8e744677ae6b8e181075e33abb570c16ceb89e6d08fc",
    "prototypes/smorgasbord-6b-specialists/README.md": "6b8f2e96c9328f6624644adb7107ce3329cbddf64c7051a46439b3abc9874cc1",
    "prototypes/smorgasbord-6b-specialists/recipes.json": "a88bf22b127dc6a60acdf7e873e629f018f7f4a0995f2d969704282cf8a76536"
}


def fetch_source(path: str) -> tuple[str, str]:
    """Read only pinned paths and check content before embedding it."""
    with urlopen(f"{ROOT}/{path}", timeout=30) as response:
        payload = response.read(MAX_BYTES + 1)
    if len(payload) > MAX_BYTES or hashlib.sha256(payload).hexdigest() != CHECKSUMS[path]:
        raise ValueError(f"Unexpected Cale content for {path}")
    return path, payload.decode("utf-8")


def restore_sources() -> None:
    """Build the compressed offline resource once, without running remote code."""
    with ThreadPoolExecutor(max_workers=6) as pool:
        sources = dict(pool.map(fetch_source, CHECKSUMS))
    payload = json.dumps(sources, ensure_ascii=False).encode("utf-8")
    TARGET.write_bytes(gzip.compress(payload, mtime=0))


if __name__ == "__main__":
    restore_sources()
