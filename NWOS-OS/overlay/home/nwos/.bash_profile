# Start the NWOS graphical session automatically on tty1.
if [ -z "$DISPLAY" ] && [ "$(tty)" = "/dev/tty1" ]; then
    exec startx /usr/local/bin/nwos-session
fi
