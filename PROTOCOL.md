# Nord Buds 3 Pro control protocol

Checked on product `064414`, firmware 155.155.101, from Windows 11. "Reported" = from other projects, not checked here.

## Transport

Bluetooth Classic RFCOMM, service `0000079A-D102-11E1-9B23-00025B00A5A5`. Connect by UUID and let SDP give the
channel. No handshake or token is needed.

## Frame

    AA | length (LEB128) | slice 00 | 00 | command LE16 | seq | payload length LE16 | payload

Length counts everything after itself. No checksum. A reply has bit 15 of the command set and the same seq.
`01xx` read, `02xx` events, `03xx` firmware update (never send), `04xx` write, `05xx` sent by the buds.

## Corrections to the Mac projects

| They say | What it is |
|---|---|
| HELLO `0x0100` is required | Reads the supported-command bitmap. Optional. |
| REGISTER with auth token `B5 50 A0 69` | Reply `0x8500` to "what time is it". The token is a Unix timestamp, `0x69A050B5`. |
| QUERY `0x8204` | Acknowledges an event push. Not a query. |
| 3 Pro modes: `01` on, `02` transparency, `04` off | `01` off, `02` on, `04` transparency (same as the 4 Pro). |
| EQ query `0x0105` | Firmware version. EQ is `0x010F`. |

Answer `0x0500` with `00 <unix seconds LE32>`. Reported: some firmware drops the link otherwise.

## Commands

| What | Read | Write |
|---|---|---|
| Noise mode | `010C 01 01` -> `00 01 01 <mode>` | `0404 01 01 <mode>` |
| Battery | `0106` -> `00 <n> (<part> <level, bit 7 = charging>)...` | |
| Wear | `0109` -> `00 <n> (<part> <state>)...` bit 1 = in ear | |
| Switches | `010D <n> <ids>` -> `00 <n> (<id> <value>)...` | `0403 <id> <0/1>` |
| EQ preset | `010F` -> `00 <id>` | `0406 <id>` |
| BassWave level | `0124` -> `00 F6 0A <level>` | `041B F6 0A <level>` (-10..10) |
| Gestures | `0108 02 03 01` -> `00 <n> (<side> 01 <gesture> <action>)...` | `0401 <n> <whole table>` |
| Firmware | `0105` -> text triples `part,type,version`; type 2 is firmware | |
| Ring buds (reported) | | `0400 <1/0>` |

- Modes: `01` off, `02` on at the last level (write only), `04` transparency, `10` max, `20` moderate, `40` mild, `80` smart.
- In Smart the read returns the level it picked, and a push `0204 03 01 01 80` follows with the true mode.
  `0204 03 04 01 <level>` names the picked level. Trust the push.
- Write status `0E`: no bud in an ear (reported).
- Switch ids: `04` wear detection, `06` game mode, `11` dual connection (not toggled here), `1D` BassWave.
- EQ: `03` balanced, `04` clear vocals, `05` bass (names reported).
- Gestures: `01` single, `02` double, `03` triple, `04` hold, `06` long hold.
- Actions: `00` none, `01` play/pause, `03` assistant, `05` previous, `06` next, `08` noise control, `0B`/`0C` volume, `11` game mode.
- Pushes: `0204` with `01` battery, `02` wear, `03` noise mode, `05` game mode, `06` known devices (contains other people's
  device names and addresses; do not log). `0503 <n> (<id> <value>)...` switches, `0504 <id>` EQ.
