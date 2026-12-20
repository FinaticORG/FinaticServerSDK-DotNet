# Generator template overrides

`IHttpClientBuilderExtensions.mustache` replaces the openapi-generator v7.18.0 `csharp/generichost` template of the
same name (`templateDir` in `config/openapi-generator.yaml`). The only change: `AddRetryPolicy` retries a request only
when `FinaticRetryHandler.IsRetryableRequest` allows it (GET/HEAD/OPTIONS, or a write with an `Idempotency-Key`),
matching the shared `retry.json` vector (COV15-29). Edit the template, then run `scripts/generate.sh`; never edit
`src/Finatic.Server/Extensions/IHttpClientBuilderExtensions.cs` by hand.
