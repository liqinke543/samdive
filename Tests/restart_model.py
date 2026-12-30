"""Offline decision model of the two legacy restart failures. No C# execution."""
from copy import deepcopy

def restart(image, journal):
    state = deepcopy(image)
    if journal and state["pending"]:
        return None
    name = state["pointer"]
    if name in state["registered"] and name in state["owned"]:
        return state["owned"][name]
    return None

base = dict(registered={"a"}, owned={"a":"A"}, pointer="a", pending=False)
for operation, expected in [("failed switch and rollback","B"),("failed pointer clear","A")]:
    disk = deepcopy(base)
    disk["pending"] = True
    if expected == "B":
        disk["registered"].add("b")
        disk["owned"]["b"] = "B"
        disk["pointer"] = "b"
    assert restart(disk, journal=False) == expected
    assert restart(disk, journal=True) is None
    print(operation, "legacy model:", expected, "journal model: refused")
