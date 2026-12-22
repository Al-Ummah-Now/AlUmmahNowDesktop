// Writes the trial picture as raw NV12, 30 a second, to standard output: ffmpeg feeds it to a v4l2loopback camera.
#include "picture.h"
#include <stdio.h>
#include <stdlib.h>
#include <time.h>

int main(int count, char** args)
{
    static uint8_t frame[TRIAL_WIDTH * TRIAL_HEIGHT * 3 / 2];
    int camera = count > 1 ? atoi(args[1]) : 1;
    struct timespec next, now;
    clock_gettime(CLOCK_MONOTONIC, &next);
    for (;;)
    {
        clock_gettime(CLOCK_REALTIME, &now);
        trial_picture(frame, TRIAL_WIDTH, (int64_t)now.tv_sec * 1000 + now.tv_nsec / 1000000, camera);
        if (fwrite(frame, sizeof frame, 1, stdout) != 1 || fflush(stdout)) return 0;
        next.tv_nsec += 33333333;
        if (next.tv_nsec >= 1000000000) { next.tv_nsec -= 1000000000; next.tv_sec++; }
        clock_nanosleep(CLOCK_MONOTONIC, TIMER_ABSTIME, &next, NULL);
    }
}
