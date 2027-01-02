"""Read the isolated feature profile shared by desktop and both Android builds."""
from pathlib import Path
import re
import sys
import xml.etree.ElementTree as ET


def feature():
    entry = ET.parse(Path(__file__).resolve().parents[2] / "Directory.Build.props").find(
        "./PropertyGroup[@Label='XcanPatchPreview']")
    data = {e.tag: e.text for e in entry}
    for key, prefix in (("XcanMobileId", ""), ("XcanFdroidId", "fdroid.")):
        suffix = data[key].removeprefix("org.canadaverse.meshcore.xcan." + prefix)
        if not re.fullmatch("p[0-9]+p[0-9]+", suffix):
            raise ValueError(f"Invalid isolated ID for {key}")
    data["Archive"] = data["Product"].replace(" ", "-") + "-unsigned.apk"
    return data


if __name__ == "__main__":
    print(feature()[sys.argv[1]])
