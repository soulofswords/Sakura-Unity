"""Add Sakura's opaque App Store icon to a generated Unity iOS project."""

import argparse
import json
from pathlib import Path

from PIL import Image


def prepare(project: Path) -> None:
    source = Path(__file__).resolve().parents[1] / "Assets/Resources/Sakura/MobileLogo.png"
    catalog = project / "Unity-iPhone/Images.xcassets/AppIcon.appiconset"
    manifest_path = catalog / "Contents.json"
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    icon_name = "Icon-AppStore-1024.png"
    with Image.open(source) as image:
        icon = image.convert("RGBA").resize((1024, 1024), Image.Resampling.LANCZOS)
        background = Image.new("RGB", icon.size, "white")
        background.paste(icon, mask=icon.getchannel("A"))
        background.save(catalog / icon_name)
    images = [entry for entry in manifest["images"] if entry.get("idiom") != "ios-marketing"]
    images.append({"filename": icon_name, "idiom": "ios-marketing", "scale": "1x", "size": "1024x1024"})
    manifest["images"] = images
    manifest_path.write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("project", type=Path)
    prepare(parser.parse_args().project)
