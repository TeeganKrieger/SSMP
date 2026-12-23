# Network simulator

A bad connection on purpose, for testing with high ping. It sits on the server, on the datagrams between it and its
clients, below everything SSMP does itself (packets, ACKs, resends, connection chunks, keep-alives). Off unless switched
on at runtime, not in the settings UI, never saved: a server restart is clean.

## Use

Command for authorized users (chat in game, or the server console):

    /netsim <delay ms> [jitter ms] [loss %] [duplicate %] [reorder %] [in|out|both] [client <id>] [local]
    /netsim off
    /netsim status

* All values are **one way and per direction**: `/netsim 100` adds 200 ms of ping.
* `in` is what the server receives, `out` what it sends. Without either, both.
* Without `client`, all players except the one who hosts in this game. `local` includes the host. `client <id>` sets a
  rule for one player (IDs as in `/list`), which replaces the general one for them, also if they are the host.
* Every command sets the rule for its target and direction; `off` removes them all. `/netsim 0 0 0 client 2` keeps
  client 2 clean while the others are not.
* Everybody gets a chat line when it is switched on, changed or off.

Examples: `/netsim 80 20 2` (ping +160 ms, some jitter, 2 % loss), `/netsim 150 30 5 out client 1`,
`/netsim 40 10 0 0 3 local`.

Test tools call `SSMP.Networking.Server.NetworkSimulator.Run(string)` by reflection, with what follows `/netsim`; it
returns the answer.

## What it does and does not do

* Order is kept also with jitter. Only `reorder` lets later datagrams overtake (by holding one back 40 ms more).
* The host is recognised by loopback address and auth key (Steam: the local user), so a second game on the same
  machine is not mistaken for it.
* Steam transport: what Steam delivers reliably, and everything received from it, is only delayed. Loss, duplicates
  and reordering apply to what the server sends unreliably.
* UDP and hole punch: a real network's duplicates are stopped by DTLS. The simulator duplicates above DTLS, so
  `duplicate` shows problems that only Steam could have in reality. Loss and reordering are realistic.
* The DTLS handshake is below the simulator and is not affected.
* Switching off sends what waits at once, in order. A disconnect or server stop drops what waits for that connection.
  The last datagram of a connection that the server closes goes out directly.
* Limits: 2000 ms per datagram, 8192 waiting datagrams (logged when reached).
