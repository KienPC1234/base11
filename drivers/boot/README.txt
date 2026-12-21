Drop extracted storage controller driver folders (Intel VMD/RST, NVMe) containing .inf/.sys/.cat files here.

base11 automatically injects any .inf drivers found under drivers/boot/ into:
  - sources\boot.wim (index 2, Windows Setup)
  - sources\install.wim (index 1, installed OS)

Binary driver files (*.sys, *.inf, *.cat, *.dll) are ignored by Git.
