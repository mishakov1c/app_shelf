# QR encoder provenance

Source: [manuelbl/QrCodeGenerator 1.4.0](https://github.com/manuelbl/QrCodeGenerator/tree/aa5947f38216ee9fb3beeb4fb5c43524630e0737/QrCodeGenerator), MIT, exact peeled tag commit `aa5947f38216ee9fb3beeb4fb5c43524630e0737`, derived from Project Nayuki. Six encoder files only; optional advanced segmentation, demos and builds excluded. Source headers retained; embedded `LICENSE-MIT.txt` includes both copyright holders.

Mechanical C#5 lowering only: nameof expressions to literal parameter names, getter-only auto-properties to private setters (constructor/encoder ownership unchanged), three interpolated output/error strings to invariant String.Format, remove one numeric separator (1_000_000 → 1000000). Normalize line endings. No change to QR encoding algorithm. Original raw checkout SHA256 (Windows checkout CRLF convention):
- `BitArrayExtensions.cs`: `d112cb45019806a0f49ad8280eb2509dac4ba7a075fc158ec2a05ad3dd328e7e`
- `DataTooLongException.cs`: `73639cd02ce8850b9534c9ad932cf951fad1246c8ec20aa476e628e1ece5dd00`
- `Objects.cs`: `b3a5129134c9687f23379e5a0b9c9380dce97d1e8530c8a2b159abfa0c52165f`
- `QrCode.cs`: `0aa06b08940599f894e6e930ab00e76f78645a144bd27b1a9462f68423691ecf`
- `QrSegment.cs`: `adcb7728e97afe78af934a26c91913045c10e5ab6265b860bc942e5c72530425`
- `ReedSolomonGenerator.cs`: `c4fdc1ec3635b3aff1e6905ed0a510847afb02d21d55ef07412001048917038d`
