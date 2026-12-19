# RFC: CidDock v1.0 — Trustless Verified IPFS Retrieval (`CidDock.Trustless`)

- **Status:** Draft (Grant Proposal Technical Specification)
- **Target Version:** v1.0.0
- **License:** MIT / Apache-2.0 (dual-licensed for core library)
- **Working Baseline:** CidDock v0.2.0 (Windows Desktop + Chrome/Edge MV3 Extension)

---

## 1. Motivation

CidDock v0.2.0 solves usability and credential hygiene for users retrieving IPFS resources through dedicated gateways (8-way HTTP Range concurrency, crash-safe `.part` resume, UnixFS directory downloads, DPAPI / PBKDF2-600k secret vaults, same-origin redirect blocking, and zero-token download history).

However, v0.2.0 still operates under a **trusted gateway model**:
1. It trusts the HTTP gateway to return authentic bytes matching the requested CID.
2. It extracts `/ipfs/<CID>` from `delegated-ipfs.dev` IPNS records without local cryptographic signature verification.
3. Its desktop core is Windows-coupled, leaving .NET / Linux / macOS developers without a reusable verified retrieval library or CLI.

**v1.0 bridges this gap** by introducing a zero-native-dependency, cross-platform **.NET 8 Trustless Retrieval Library (`CidDock.Trustless`)**, a companion **cross-platform CLI (`ciddock-cli`)**, and first-class **Verified Mode** integration across the CidDock desktop app and browser extension.

---

## 2. Architecture Overview

```text
┌─────────────────────────────────────────────────────────────────────────┐
│                        User Interfaces & Clients                        │
│   Windows Desktop (WPF + WebView2)  │  ciddock-cli (Win/Linux/macOS)   │
│   Chrome / Edge MV3 Extension (verified handoff & Edge Add-ons Store)   │
└──────────────────────────────────┬──────────────────────────────────────┘
                                   │
                                   ▼
┌─────────────────────────────────────────────────────────────────────────┐
│            CidDock.Trustless (.NET 8 Cross-Platform NuGet)              │
│  ┌─────────────────────┐  ┌─────────────────────┐  ┌─────────────────┐ │
│  │  Trustless Gateway  │  │  Streaming CARv1    │  │  Local IPNS     │ │
│  │  Client (IPIP-402)  │─▶│  & Multihash        │  │  Record Verifier│ │
│  │  Multi-GW Failover  │  │  Block Verifier     │  │  (Ed25519/CBOR) │ │
│  └─────────────────────┘  └──────────┬──────────┘  └─────────────────┘ │
│                                      ▼                                  │
│                           ┌─────────────────────┐                       │
│                           │  UnixFS v1 DAG      │                       │
│                           │  Reconstructor &    │                       │
│                           │  Local .car Archive │                       │
│                           └─────────────────────┘                       │
└─────────────────────────────────────────────────────────────────────────┘
```

---

## 3. Core Technical Components

### 3.1 IPIP-402 Trustless Gateway Client & Multi-Gateway Failover
- Sends `Accept: application/vnd.ipld.car;version=1` (or `application/vnd.ipld.raw` for single raw leaves) to any compliant gateway (`trustless-gateway.link`, Kubo, Rainbow, Pinata, or self-hosted gateways).
- Supports ordered/raced gateway pools: if Gateway A returns HTTP 429/5xx or serves a block whose computed multihash does not match its CID, the client blacklists that response and fails over to Gateway B automatically.

### 3.2 Streaming CARv1 Reader & Multihash Verification
- **Early PoC already verified in-tree:** [CidBlockVerifier.cs](../src/desktop/Core/CidBlockVerifier.cs) demonstrates zero-dependency CIDv0 (Base58btc) and CIDv1 (Base32 RFC 4648) parsing with constant-time `sha2-256` (`0x12`) and `identity` (`0x00`) verification, including adversarial single-bit tamper rejection tests.
- **v1.0 expansion:**
  - Full CARv1 header (DAG-CBOR roots) + varint-delimited block streaming without buffering multi-GB files in RAM.
  - Multihash support for `sha2-256` (`0x12`), `blake2b-256` (`0xb220`), and `identity` (`0x00`).
  - Strict root-to-leaf DAG linkage checks so unreferenced or substituted blocks are rejected immediately.

### 3.3 UnixFS v1 DAG Reconstruction & `.car` Archival Workflows
- Parses DAG-PB (`0x70`) + UnixFS v1 protobuf messages (`File`, `Raw`, `Directory`, `HAMTShard`) to stream verified payloads directly to CidDock's atomic `.part` files.
- Adds **Export Verified `.car`** and **Unpack Local `.car`** workflows for offline archival and reproducible dataset distribution.

### 3.4 Local IPNS Record Cryptographic Verification
- Parses IPNS Record Protobuf + DAG-CBOR V2 `data` payload per the IPFS IPNS specification.
- Verifies Ed25519 (and RSA/ECDSA) signatures locally against the peer public key embedded in the `k51...` libp2p-key CID.
- Enforces `Validity` (EOL timestamp) and monotonic `Sequence` caching to block expired or downgraded records.

### 3.5 Cross-Platform CLI (`ciddock-cli`)
- Single-binary .NET 8 CLI running on **Linux, macOS, and Windows**:
  - `ciddock verify-cid <cid> <file>` — verify local file/raw block integrity
  - `ciddock get <cid> --gateway <url> --verify` — streaming verified download via CARv1
  - `ciddock unpack <archive.car> --out <dir>` — verified local CAR extraction
  - `ciddock resolve-ipns <k51...>` — cryptographically verified IPNS resolution

---

## 4. Verification & Interoperability Matrix

Planned automated test suites (xUnit + CI matrix across `ubuntu-latest`, `macos-latest`, `windows-latest`):
1. **Cryptographic & Adversarial Tests:** Corrupted block payloads, mismatched CIDs, truncated varints, cyclic DAG links, expired/forged IPNS signatures, and fuzz testing on malformed CAR streams.
2. **Gateway Interoperability:** Verified end-to-end fixtures compatible with Kubo, Rainbow, `trustless-gateway.link`, and Pinata dedicated gateways.
3. **Performance Benchmarks:** Memory ceiling (< 64 MB RAM for multi-GB streaming CAR verification) and throughput comparison between Strict Verified Mode and Fast Range Mode.
