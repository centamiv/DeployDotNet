# Variables: DOTNET_CHANNELS (e.g. "10.0 11.0")

log "Installing .NET SDK: ${DOTNET_CHANNELS}"
# Microsoft-supported route on Ubuntu: Ubuntu archive, then the dotnet/backports PPA.
# All channels come from the same feed and live side by side in /usr/lib/dotnet.
for ch in ${DOTNET_CHANNELS}; do
  pkg="dotnet-sdk-${ch}"
  if dpkg -s "$pkg" >/dev/null 2>&1; then
    echo "$pkg already installed"; continue
  fi
  if ! apt-cache show "$pkg" >/dev/null 2>&1; then
    if ! grep -rqs "dotnet/backports" /etc/apt/sources.list.d/; then
      log "Adding the dotnet/backports PPA"
      add-apt-repository -y ppa:dotnet/backports
      apt-get update -y
    fi
  fi
  apt-cache show "$pkg" >/dev/null 2>&1 || die "$pkg is not available for this Ubuntu version"
  apt_install "$pkg"
done
dotnet --list-sdks
