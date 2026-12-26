# Tools image, not the tunnel

This folder ships the short book and, later, the offline tests. It does not run the VPN.

Windows RAS and the kill switch stay on a Windows machine. A Linux container that claims to arm that lock is a lie.

## Run the book

```text
docker compose -f docker/compose.yaml run --rm book
```

It prints the file names of the pages. It does not need the network after the image exists.

## Later

The scrubber and host-name tests are in `tests/`, but no `tools` service runs them yet. Add it to `docker/compose.yaml` as a second service. Same rule: offline, read-only repo, write reports to a local folder.
