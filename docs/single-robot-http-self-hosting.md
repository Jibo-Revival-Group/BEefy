# Single-Robot HTTP Self-Hosting

BEefy issues credentials the way the stock cloud did:

- notification/API sockets get a `robot` token from `Notification.NewRobotToken`
- NeoHub listen and proactive sockets get a `hub` token from `Account.CreateHubToken`

It does not require them. The hub routes (`/listen`, `/v1/listen`, `/proactive`,
`/v1/proactive`) and the notification socket are accepted with or without a token,
over plain `ws://` or `wss://`, in every deployment mode
(`WebSocketRequestCoordinator`, `WebSocketTransportPolicy`). Sockets that present
the same token share one session; a tokenless socket gets its own per-connection
session, so several robots without tokens don't mix their turns. The text
`v1/listen` is a route, never treated as a token.

## Diagnosing an incomplete robot override

The entrypoint and Hub settings are independent. For one process listening on
`10.0.0.80:24605`, use all five values:

```json
"override": {
  "entrypoint_hostname": "10.0.0.80",
  "entrypoint_port": 24605,
  "hub_hostname": "10.0.0.80",
  "hub_port": 24605,
  "hub_secure": false
}
```

An override that omits `entrypoint_port` can leave token issuance pointed at the
stock endpoint. Omitting `hub_secure: false` can make Jetstream attempt TLS
against the local endpoint. Typical evidence is a combination of:

- robot: `WebSocket Exception: Not authorized`
- server: TLS `unknown ca` when the robot tries HTTPS
- robot: `Host not found: api.jibo.com` when local DNS is incomplete

The local DNS override must also resolve `api.jibo.com` to the self-host server;
Jetstream configuration alone does not redirect every robot subsystem.

## Tokenless compatibility setting (no longer needed)

Earlier builds rejected tokenless hub sockets unless a single-robot LAN mode was
enabled with `OpenJibo__Deployment__Mode=self-hosted-isolated` and
`OpenJibo:SelfHosted:AllowTokenlessSingleRobotHub=true`. That setting still appears
in the admin config list and in `SingleRobotHttpHubAccessGuard`, but the socket path
no longer consults it: tokenless hub sockets are accepted in every mode. The
`OPENJIBO_ALLOW_TOKENLESS_SINGLE_ROBOT_HUB` variable was never read by the code; the
environment form of the key is `OpenJibo__SelfHosted__AllowTokenlessSingleRobotHub`.

Because hub sockets need no credential, anyone who can reach the port can open
one. Keep a self-hosted server on a trusted LAN or behind a proxy you control,
and don't port-forward it to the internet unless that exposure is acceptable.
