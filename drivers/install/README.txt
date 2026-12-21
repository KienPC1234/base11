Drop extracted runtime driver folders (Wi-Fi, LAN, Chipset, Audio) containing .inf/.sys/.cat files here.

base11 automatically injects any .inf drivers found under drivers/install/ into:
  - sources\install.wim (index 1, installed OS)

Binary driver files (*.sys, *.inf, *.cat, *.dll) are ignored by Git.
