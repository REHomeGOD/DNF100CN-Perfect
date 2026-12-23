#!/usr/bin/env python3
"""Schema self-test for the GM workbench save-file paths.

No dotnet is available on the authoring machine, so this mirrors the exact
field paths Store.cs edits, against a fabricated store.json/auction.json
derived from the FreshRoot models (CharStore.FileDb, AccountRow, CharRow,
GuildCN, AuctionHouse.AuctionState). It validates the schema assumptions,
not the C# code itself. Run: python3 tests/selftest.py
"""
import copy
import json
import os
import tempfile

EXP = [1000, 2035, 3315]  # head of CharStore.ExpThresholds; level n -> EXP[n-2]


def make_store():
    state1 = {"job": 0, "grow_type": 1, "level": 50, "exp": 116875,
              "gold": 12345, "cera": 500, "fatigue": 100, "fatigue_day": "20261223",
              "inventory": [[9, 100000001, 1], [65, 3033, 10]],
              "unknown_future_field": {"keep": [1, 2, 3]}}
    state2 = dict(state1, level=10, gold=7, cera=500)
    return {
        "Accounts": [{"Id": "alice", "Created": 1700000000, "PasswordHash": "x"}],
        "Characters": [
            {"Id": 1, "AccountId": "alice", "Slot": 0, "Name": "甲",
             "Level": 50, "Job": 0, "StateJson": json.dumps(state1)},
            {"Id": 2, "AccountId": "alice", "Slot": 1, "Name": "乙",
             "Level": 10, "Job": 0, "StateJson": json.dumps(state2)},
        ],
        "NextCharId": 3,
        "AccountCera": {"alice": 500},
        "Guilds": {"Serial": 1,
                   "Groups": {"1": {"Id": 1, "Name": "測試公會", "Leader": 1,
                                    "Created": 1, "Notice": "", "Xp": 10,
                                    "Funds": 20, "Crystals": 3, "Tier": 5,
                                    "Promotion": 0, "Wins": 0}},
                   "People": {"1": {"Guild": 1}, "2": {"Guild": 1}}},
        "SomeFutureSection": {"do": "not drop"},
    }


def atomic_write(path, obj):
    tmp = path + ".tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(obj, f, ensure_ascii=False)
        f.flush()
        os.fsync(f.fileno())
    os.replace(tmp, path)


def main():
    store = make_store()
    chars = {c["Id"]: c for c in store["Characters"]}

    # gold: Characters[].StateJson (string) -> .gold
    st = json.loads(chars[1]["StateJson"])
    assert st["gold"] == 12345
    st["gold"] = 99999
    chars[1]["StateJson"] = json.dumps(st)

    # cera: AccountCera[account] authoritative + mirror into every char
    store["AccountCera"]["alice"] = 8000
    for c in store["Characters"]:
        s = json.loads(c["StateJson"])
        s["cera"] = 8000
        c["StateJson"] = json.dumps(s)
    assert all(json.loads(c["StateJson"])["cera"] == 8000
               for c in store["Characters"])

    # level: state.level + state.exp (threshold) + roster Level mirror
    st = json.loads(chars[2]["StateJson"])
    st["level"] = 3
    st["exp"] = EXP[3 - 2]
    chars[2]["StateJson"] = json.dumps(st)
    chars[2]["Level"] = 3
    assert json.loads(chars[2]["StateJson"])["exp"] == 2035

    # guild view: Guilds.Groups/People, int keys serialized as strings
    groups = store["Guilds"]["Groups"]
    people = store["Guilds"]["People"]
    assert groups["1"]["Name"] == "測試公會"
    assert sum(1 for m in people.values() if m["Guild"] == 1) == 2

    # unknown fields survive a JsonNode-style round trip
    with tempfile.TemporaryDirectory() as d:
        path = os.path.join(d, "store.json")
        atomic_write(path, store)
        back = json.load(open(path, encoding="utf-8"))
    assert back["SomeFutureSection"] == {"do": "not drop"}
    st = json.loads(back["Characters"][0]["StateJson"])
    assert st["unknown_future_field"] == {"keep": [1, 2, 3]}
    assert st["inventory"][0] == [9, 100000001, 1]

    # mail: auction.json Mails append + NextId bump (QueueAuctionMail shape)
    auction = {"NextId": 41, "Listings": [], "Bids": [], "History": [],
               "Mails": []}
    now = 1700000000
    mail = {"Id": auction["NextId"], "ToCharId": 1, "ToAccount": "alice",
            "Sender": "GM", "Title": "GM發放", "Body": "x", "Gold": 0,
            "Cera": 0, "Items": [{"ItemId": 3033, "Count": 5,
                                  "Claimed": False}],
            "CreatedAt": now, "ExpiresAt": now + 30 * 86400,
            "Read": False, "Claimed": False, "GoldClaimed": False,
            "Saved": False}
    auction["Mails"].append(mail)
    auction["NextId"] += 1
    assert auction["NextId"] == 42 and auction["Mails"][0]["Id"] == 41
    assert copy.deepcopy(auction) == auction

    print("selftest OK: store/auction field paths verified")


if __name__ == "__main__":
    main()
