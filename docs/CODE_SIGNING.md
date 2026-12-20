# Code signing — By Hamko

The Windows build workflow signs the published application, KKT utility, database reset utility, installer, and included EXE/DLL files with the self-signed code-signing certificate whose subject is `CN=By Hamko`.

## GitHub Actions secrets

Configure these repository secrets under Settings → Secrets and variables → Actions:

- `SIGNING_CERTIFICATE_PFX_BASE64`: Base64-encoded contents of the password-protected PFX file.
- `SIGNING_CERTIFICATE_PASSWORD`: Password used to protect that PFX file.

Never commit the PFX file or disclose its password. The public `.cer` certificate may be distributed to computers that need to trust the signature.

## Local certificate files

The certificate creation script writes:

- `By-Hamko-CodeSigning.pfx`: private key; keep confidential and backed up securely.
- `By-Hamko-CodeSigning.cer`: public certificate; safe to distribute.

A self-signed certificate identifies the signer as By Hamko but is not independently validated by a public certificate authority. To establish local trust on another Windows computer, import the public certificate into the appropriate Trusted Root Certification Authorities and Trusted Publishers stores.

The build workflow verifies Authenticode signatures after signing. A successful CI build alone does not mean a self-signed certificate is trusted on every end-user computer.
