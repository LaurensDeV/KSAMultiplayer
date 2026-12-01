# Infrastructure

`ksamp.gg`, the dedicated server behind it and the server directory at `servers.ksamp.gg`, as
code. Both answer at the names they had first as well, `mp.ksarmory.com` and
`servers.ksarmory.com`, which games from before the newer names have compiled in and remembered. OpenTofu, two layers, the same R2 bucket for state that the
domain's other infrastructure uses.

| Layer | State key | What it owns |
| --- | --- | --- |
| `infra/dns` | `ksamultiplayer/dns.tfstate` | the Cloudflare records |
| `infra/server` | `ksamultiplayer/server.tfstate` | the game containers, the world's volume, the directory container, the `ops` user |

The split is by change cadence: the record never changes, the image changes on every release. It
also means a deploy never sources a token that could rewrite the zone.

## It shares a machine, and owns none of it

That machine already serves `ksarmory.com`, from a different repository and a different state. This
layer touches nothing of it:

- **Its own state keys.** `ksamultiplayer/*`, never `ksarmory/*`. Nothing is shared but the bucket.
- **Its own record.** `mp` is declared here as an address record. It is deliberately *not* in the
  zone's `subdomains` set, which is CNAMEs for names Caddy serves — this one is UDP and Caddy
  serves nothing on it.
- **Its own containers.** Not Swarm services. The game server is on no shared network and is
  reached by nothing else on the machine.
- **Its own volume.** `ksamp-world`, marked `prevent_destroy`.

The one exception is the directory, which has to be reachable over HTTPS and so has to be reachable
by that machine's Caddy. It joins the `ksarmory` network **by name**, which is a reference and not
ownership: this layer never creates or destroys that network, so the repository that does is
unaffected. Set `directory_network` to `""` to publish a loopback port instead and share nothing.

The other exception is the `ops` user, which is the machine's and not a container's: an account, a
block in `/etc/ssh/sshd_config.d`, a rule in `/etc/sudoers.d` and two scripts, all named for this
project ([Operators over SSH](#operators-over-ssh)). Nothing of the machine's own is edited; they are
files beside its own.

A `tofu destroy` here removes this project's DNS records, its containers and nothing else. It leaves
the `ops` user: set `KSAMP_OPS_KEYS` to `{}` and apply first, which takes it away.

## The directory

`servers.ksamp.gg` is the list of servers the mod's browser reads, and it is a container of this
layer's like any other: `directory_image` by digest, `directory_name` for what it calls itself on a
row. Empty `directory_image` means not deployed, which is also how it is taken away.

**Two halves, in two repositories.** This layer owns the container. The name and the TLS in front of
it belong to KSArmory, which owns this machine's Caddy, so standing the directory up took one line
in that repository's Caddyfile and one entry in its `subdomains`, and two more names on the same
line since:

    servers.ksarmory.com, servers.ksamp.gg, ksamp.gg -> reverse_proxy ksamp-directory:8080

The last is the domain itself, over HTTPS: the directory's page of every server is what a browser
gets at `https://ksamp.gg`, while the same name over UDP 50100 is the first server. The two do not
meet, since Caddy holds 80 and 443 and nothing else.

Nothing here can make that change, because nothing here owns that state. With `directory_network`
set, Caddy reaches the container by name on the shared network, exactly as it reaches feedback; with
it empty, the container publishes `directory_port` on the loopback and Caddy reaches it at the bridge
gateway instead.

**Changing anything in KSArmory's services layer is a CI job, not a local apply.** A local
`tofu apply` there writes live settings back from whatever the local environment holds, which blanks
the ones it does not know; and targeting Caddy alone does not help, because `depends_on` pulls the
other services in with it. Make the change through that repository's pipeline.

The directory needs **outbound UDP**, since probing is the whole of how it learns anything, and
inbound HTTP from Caddy. It keeps nothing on disk and has no volume: every entry is listed only
while a probe answered recently, so a restart refills from the next round of heartbeats and is wrong
for one heartbeat interval.

## More than one world on the machine

One address carries one UDP port once, so a second world needs a port of its own. An address record
cannot carry a port, so each world past the first also gets an **SRV record**, which can:

    _ksamp._udp.cars.ksamp.gg.  300  IN  SRV  0 0 50101 cars.ksamp.gg.

Set `worlds` and both records are made for each:

    export TF_VAR_worlds='{ cars = { port = 50101 } }'

The mod reads SRV, so a player types `cars.ksamp.gg` and nothing else. It asks only when no
port was typed: `cars.ksamp.gg:50101` is the player being specific and is dialled as written,
which is also the way in when a resolver mangles SRV or drops it. The address record is there so
that fallback works and so the name resolves for everything else.

Two things to know when it looks broken. Nothing but the mod consults an SRV record -- `ping` and a
browser never will -- so check it with `dig +short SRV _ksamp._udp.cars.ksamp.gg` and not by
pinging the name. And a world's record must stay unproxied: a proxied name resolves to Cloudflare,
which carries no UDP, so the name would resolve perfectly and never connect.

## Two zones

The records are kept once for each zone, by the same files, in a workspace apiece. `default` is
`ksarmory.com`, where the first server is `mp` and the directory's name is the site's own.
`ksamp-gg` is `ksamp.gg`, a zone with nothing else in it: the first server is the domain itself
(`host` empty), the cars world is `cars`, and the directory's name is declared here
(`directory_host`), though the site block that answers at it is still in whichever layer owns the
machine's Caddy.

    set -a; source .env.ksamp-gg; set +a      # the zone's own token and id, and TF_VAR_domain
    export TF_VAR_host="" TF_VAR_directory_host=servers TF_VAR_worlds='{ cars = { port = 50101 } }'
    tofu init -backend-config=backend.hcl
    tofu workspace select -or-create ksamp-gg
    tofu plan

A world's name in a zone is only what a player types. The world itself -- its container, its
volume and the `id` a mod manager knows it by -- is its key in `infra/server`'s map, which stays
`mpcars` whatever it is called under either domain. Both zones' names go to the one machine, and
the older ones are kept: a game from before the newer names has them compiled in and remembered.

`infra/server` takes the same map and gives each world a container and a volume of its own:

    export TF_VAR_worlds='{ mpcars = { port = 50101 } }'

Anything left out of a world's entry is the first server's: its player limit, its snapshot interval,
its memory ceiling. `server_name` defaults to the world's own name, which is what the panel shows,
and so does `id`, the server's setting of that name: what a mod manager knows the world's mods by,
so renaming a world in this map makes it a new list to every player who has installed its mods.

Then the firewall rule, for the reason the first port's is there — Docker reaches the port without
it, and the rule is how a reader knows that was meant:

```bash
ufw allow 50101/udp comment 'KSA Multiplayer: mpcars'
```

Each world has a console of its own, `docker attach ksamp-mpcars`, and admins of its own: `admins.json`
lives in the volume, so being an admin of one world is nothing in another. `tofu output worlds` in
either layer prints what a player types, which container holds which console, and which volume holds
which save.

**A world is its own container on purpose.** One of them filling its memory, wedging or being
restarted leaves the others running, which is the whole reason these are not one process hosting
several worlds. They share the machine, and the release unless a world says otherwise.

### A world on a build and a set of mods of its own

A world's entry may name an `image`, and then it runs that build until the entry changes, whatever
is released meanwhile; and `mods`, which is what that server turns a player away for not having.
That is a second server for a mod that is not released yet, or for players who run another mod
beside this one:

    export TF_VAR_worlds='{ mpcars = {
      port        = 50101
      server_name = "Cars"
      image       = "ghcr.io/<owner>/ksamp-server@sha256:..."
      mods        = "Core,KSAMultiplayer,FastAndPurrious@0.1.12+8b152a3"
    } }'

**The image** is any build of the server. A release has one, and `gh workflow run "Server image"
--ref <branch>` builds one from a branch and prints the line with its digest. A game and a server
that speak different protocol versions refuse each other by name, so the server's build is already
what holds players to a build of this mod that speaks its protocol: a version on `KSAMultiplayer`
in the list below turns away every player at each release until somebody changes it, for nothing
the protocol number does not already say.

**The mods** are ids separated by commas, as the `mods` setting takes them, and each may be held
to a version after an `@`. A game says what it has with the version each mod's own assembly
carries, which for a mod built from a repository ends in the commit: `0.1.12+8b152a3f...`. So
`FastAndPurrious` wants the mod at any version, `FastAndPurrious@0.1.12` wants that release
whatever commit built it, and `FastAndPurrious@0.1.12+8b152a3` wants that build and no other. A
player with another is told which one the server wants. The version a build carries is in its log's
first lines, and in the refusal of a server that wants a different one. `optional_mods` is the
`optional-mods` setting: mods a player may have on or off at any version, for a world that lets
players keep mods that change only their own game. `ksa_build` and
`empty_world` are the settings of the same names, and so are `advertise` and `advertise_as`:
`advertise = true` with `advertise_as = "cars.ksamp.gg"` puts the world in a game's server list
under that name and the world's own port. The first server's are variables of their own,
`advertise`, `advertise_as` and `server_id`.

**Without a release**, `.github/workflows/worlds.yml` applies the other worlds alone. It reads
them from the repository variable `KSAMP_WORLDS`, which is the same text as `TF_VAR_worlds`, and
reads what the first server and the directory run now out of the state, so neither is touched:

    gh variable set KSAMP_WORLDS --body '{ mpcars = { port = 50101, image = "...", mods = "..." } }'
    gh workflow run Worlds                 # shows the plan
    gh workflow run Worlds -f apply=true

Given `-f directory=ghcr.io/<owner>/ksamp-directory@sha256:...`, the digest the Directory image
workflow prints, it puts the directory on that build as well: the directory's page changes
between releases, and nothing a player installs changes with it.

A deploy passes the same variable, so a release leaves these worlds as they are: taken
out of it, a release would plan to remove their containers and stop at their volumes. The
firewall rule and the DNS layer's records are still typed by hand, as above.

**Removing a world is deliberately awkward.** Its volume is `prevent_destroy`, so taking the entry
out of the map fails the plan instead of deleting a world's save. Take it out of the state and remove
the volume by hand if that is really what is meant.

## Applying

Each layer takes the same two files, both gitignored and neither belonging in a commit:

```bash
cd infra/<layer>
cp .env.example .env               # what this layer needs
cp backend.hcl.example backend.hcl # R2 credentials for the state
chmod 600 .env backend.hcl

set -a && source .env && set +a
tofu init -backend-config=backend.hcl
tofu plan
```

The Cloudflare token needs **Zone:Read** and **DNS:Edit** on this zone alone. The server layer needs
no token at all beyond SSH to the machine: the image is public.

## Releasing

A `v*` tag goes through **Release**, which builds the image, the mod's zip and the server's
executables and publishes them together. Putting a release on the machine is **Deploy**, which the
release calls once it is published, which runs every half hour after that, and which can be run
by hand. Nothing is copied by hand and no digest is pasted anywhere.

Deploy runs the newest release that speaks the protocol of the newest release the content index
lists (`tools/deploy-pick.py`), the index being what mod managers install from. A release that keeps
`Wire.Version` refuses nobody, so it goes out as soon as it is published. One that changes it refuses
every game of the one before, so it waits until players can install it: the index can take hours to
list a release, and the first half-hourly run after it does deploys it. To put one on regardless:

    gh workflow run Deploy -f release=v0.24.0

A run whose choice the machine already runs changes nothing, the directory included. A run that is
not by hand never moves the server backwards, nor off a build that is no recent release, since
either was put there by hand on purpose.

It needs five repository secrets, and without them the deploy is skipped with a notice rather than
failing -- the release itself still happens, and `tofu apply` by hand still works:

| Secret | What |
| --- | --- |
| `DEPLOY_SSH_KEY` | a private key authorised for `ssh_user` on the machine; the provider tunnels the Docker API over it |
| `TF_STATE_BUCKET` | as in `backend.hcl` |
| `TF_STATE_ENDPOINT` | as in `backend.hcl` |
| `TF_STATE_ACCESS_KEY` | as in `backend.hcl` |
| `TF_STATE_SECRET_KEY` | as in `backend.hcl` |

An apply replaces the container, so anybody playing is dropped for the few seconds it takes to come
back. The world is in the `ksamp-world` volume and is not touched. A release that changes
`Wire.Version` locks every player out until they install that release's mod, which is the point of
the version and not a fault of the deploy.

A push to `main` that touches the server still builds an image through **Server image**, but
deploys nothing: what the machine runs is a release.

To deploy by hand anyway -- an image from `main`, which the half-hourly runs then leave alone:

1. Take both digests from the runs' summaries into `infra/server/.env`:
   `export TF_VAR_server_image=ghcr.io/<owner>/ksamp-server@sha256:...`
   `export TF_VAR_directory_image=ghcr.io/<owner>/ksamp-directory@sha256:...`
2. `tofu apply` in `infra/server`.

**Set both, every time.** `directory_image` defaults to empty and empty means *not deployed*, so an
apply with only `TF_VAR_server_image` in the environment plans the directory's container away and
takes `servers.ksamp.gg` down. The release workflow exports both for this reason. Read the plan
before confirming it: a destroy you did not mean to ask for is in there in black and white.

By digest rather than by tag, so the machine runs the image that was built. A run whose summary has
scrolled away can be asked of the registry instead, by the commit that built it:

```bash
tag=sha-$(git rev-parse HEAD) owner=<owner>
token=$(curl -sS "https://ghcr.io/token?scope=repository:$owner/ksamp-server:pull" | jq -r .token)
curl -sSI -H "Authorization: Bearer $token" -H 'Accept: application/vnd.oci.image.index.v1+json' \
    "https://ghcr.io/v2/$owner/ksamp-server/manifests/$tag" | grep -i docker-content-digest
```

**A release is the mod and the server together.** `Wire.Version` is what a server and a game must
agree on, and a game of another version is refused by name rather than misread — so a server
deployed ahead of the mod zip is a server nobody can join.

## The port

UDP **50100**, where every server was before the default became 28500, and one of the two ports a
game asks when a player types `ksamp.gg` and nothing else. Pinned with `KSAMP_PORT`, so a volume made
afresh does not move the server to a port nothing here publishes.

`ufw` on that machine defaults to deny and lists 22, 80 and 443. Docker publishes a port by
rewriting the destination before the firewall's input chain sees it, so the server is reachable
without a rule — but that is a quirk of where Docker inserts its rules, not a decision anybody
made. The rule is there to say it on purpose:

```bash
ufw allow 50100/udp comment 'KSA Multiplayer'
```

## The console, and the first admin

The server reads its commands from standard input, so on this machine the console is whatever is
attached to the container. Over SSH:

```bash
docker attach ksamp-server
```

Type `players` to see who is on, then `op <name>` to make one of them an admin. Ctrl+P Ctrl+Q leaves
the container running; Ctrl+C would stop it, and the restart policy would bring it back up empty of
anybody attached. Nobody is an admin until somebody is opped here, and an admin needs to be connected
to be opped, since what makes them one is a token said once to their game.

From then on they type the same commands into the game's chat behind a `/`, so this is a thing done
once rather than the way the server is run. `admins.json` in the `ksamp-world` volume is the list.

## Operators over SSH

An operator who looks after the servers without being given the machine has a key for the `ops`
user, which can do four things to the KSA server containers and nothing else. `ssh ops@ksamp.gg`
is a prompt for them, with history, that `exit` or Ctrl+D leaves and half an hour of nothing typed
closes; Ctrl+C ends a `follow` and goes back to it. Each also runs on its own after the address:

```
$ ssh ops@ksamp.gg
ksamp.gg as onyx. help lists the commands; exit or Ctrl+D leaves.
ops> status
```

```bash
ssh ops@ksamp.gg status                    # each one: running, since when, restarts, memory; the machine's load and disk
ssh ops@ksamp.gg logs ksamp-server 6       # the last 6 hours, past redeploys too (1 to 72)
ssh ops@ksamp.gg follow ksamp-mpcars       # as it is written, for up to an hour
ssh ops@ksamp.gg restart ksamp-server      # a clean restart, once every 5 minutes
```

The containers are `ksamp-server` and `ksamp-<world>` for every world, and never `ksamp-directory`,
whose environment holds the key every Discord login is signed with. What comes out has every address
and user folder taken out, as the log an operator downloads in the game has, and every control
character. There is no console: that is `docker attach`, which is the machine's.

The keys are the `KSAMP_OPS_KEYS` repository variable, HCL as `KSAMP_WORLDS` is, by the name the
machine's log calls each operator, with the day the key stops working:

```bash
gh variable set KSAMP_OPS_KEYS --body '{ onyx = { key = "ssh-ed25519 AAAA...", expires = "20270527" } }'
gh workflow run Worlds -f apply=true
```

Copy a key in rather than pointing at `github.com/<name>.keys`: one read from GitHub at every login
lets whoever gets into that GitHub account onto this machine. Check its fingerprint with the operator
somewhere other than where it was sent (`ssh-keygen -lf key.pub`). An operator taken out of the map,
or past their day, is refused at the next login; `{}` takes the user off the machine.

Why it holds, since the docker group, the Docker socket and the journal are each root on the whole
machine and an operator is given none of them:

- **The key.** Its line in `/etc/ssh/authorized_keys/ops`, which is root's, says `restrict` (no
  forwarding, no `~/.ssh/rc`) and `pty`, and forces `/usr/local/sbin/ksamp-ops`. A port forward
  into the machine, to anything listening on it, is refused.
- **sshd.** `90-ksamp-ops.conf` says the same again for the user, whatever its key lines say, and
  hands `ksamp-ops` the key that logged in, which is how it knows who is asking.
- **sudo.** The user may run `/usr/local/libexec/ksamp-ops-root` as root and nothing else. That checks
  every word itself, runs every program by its path with no shell, and reads what Docker and the
  journal say through a pipe, so the terminal is never theirs and neither pages through `less`,
  which runs a shell on `!`. It names a container's fields rather than inspecting it whole, so no
  environment is ever printed. Every command and every refusal is in the machine's log:

```bash
journalctl -t ksamp-ops --since today
```

The sshd block and the sudo rule are checked before either is used (`sshd -t`, `visudo -c`), and a
bad one is taken back out, since either is a machine nobody can log in to. `tests/OpsTests.cs` holds
what the scripts hide to what `LogText` hides.

## The world

The server has no world until a player gives it one, and hands that out to everyone who joins
after. It keeps the latest save in the `ksamp-world` volume, so a restart carries on rather than
starting empty.

```bash
docker run --rm -v ksamp-world:/data -v "$PWD":/backup alpine \
    tar czf /backup/ksamp-world.tar.gz -C /data .
```

Ownership is not kept across a restart: the first player to take control of a craft after one has it.
