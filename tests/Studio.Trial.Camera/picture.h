// The picture both trial cameras show: a clock, a moving block and the same time as a strip of black and white
// cells, which scripts/go_live_viewer.js reads from the decoded video in the viewer's page.
#pragma once
#include <stdint.h>
#include <string.h>

enum { TRIAL_WIDTH = 1280, TRIAL_HEIGHT = 720, TRIAL_CELL = 24, TRIAL_CELLS = 40, TRIAL_STRIP_X = 160, TRIAL_STRIP_Y = 600 };

typedef struct { uint8_t* data; int stride; } TrialPicture;

static void trial_box(TrialPicture p, int x, int y, int w, int h, uint8_t luma)
{
    for (int row = y; row < y + h; row++) memset(p.data + (size_t)row * p.stride + x, luma, (size_t)w);
}

static void trial_digit(TrialPicture p, int x, int y, int digit)
{
    static const uint8_t shapes[10] = { 0x3f, 0x06, 0x5b, 0x4f, 0x66, 0x6d, 0x7d, 0x07, 0x7f, 0x6f };
    static const int bars[7][4] = { { 14, 0, 72, 14 }, { 86, 14, 14, 78 }, { 86, 106, 14, 78 }, { 14, 184, 72, 14 },
                                    { 0, 106, 14, 78 }, { 0, 14, 14, 78 }, { 14, 92, 72, 14 } };
    for (int i = 0; i < 7; i++)
        if (shapes[digit] >> i & 1) trial_box(p, x + bars[i][0], y + bars[i][1], bars[i][2], bars[i][3], 235);
}

// NV12, 1280x720. ms is the time since 1970 (UTC). Camera 1 is blue, camera 2 green.
static void trial_picture(uint8_t* data, int stride, int64_t ms, int camera)
{
    TrialPicture p = { data, stride };
    trial_box(p, 0, 0, TRIAL_WIDTH, TRIAL_HEIGHT, 60);
    for (int row = 0; row < TRIAL_HEIGHT / 2; row++)
    {
        uint8_t* uv = data + (size_t)(TRIAL_HEIGHT + row) * stride;
        for (int x = 0; x < TRIAL_WIDTH; x += 2) { uv[x] = camera == 2 ? 100 : 165; uv[x + 1] = camera == 2 ? 95 : 105; }
    }
    int tenths = (int)(ms / 100 % 864000), x = 165;
    int digits[7] = { tenths / 360000, tenths / 36000 % 10, tenths / 6000 % 6, tenths / 600 % 10,
                      tenths / 100 % 6, tenths / 10 % 10, tenths % 10 };
    for (int i = 0; i < 7; i++)
    {
        trial_digit(p, x, 230, digits[i]);
        x += 125;
        if (i == 1 || i == 3) { trial_box(p, x, 290, 16, 16, 235); trial_box(p, x, 360, 16, 16, 235); x += 45; }
        if (i == 5) { trial_box(p, x, 412, 16, 16, 235); x += 45; }
    }
    trial_box(p, (int)(ms / 3 % (TRIAL_WIDTH - 80)) & ~1, 90, 80, 80, 200);
    // Hundredths of a second in 32 bits, then their four bytes combined as a check
    uint32_t value = (uint32_t)(ms / 10);
    uint8_t check = (uint8_t)(value ^ value >> 8 ^ value >> 16 ^ value >> 24 ^ 0xa5);
    uint64_t code = (uint64_t)value << 8 | check;
    trial_box(p, TRIAL_STRIP_X - 24, TRIAL_STRIP_Y - 24, TRIAL_CELL * TRIAL_CELLS + 48, 96, 126);
    for (int i = 0; i < TRIAL_CELLS; i++)
        trial_box(p, TRIAL_STRIP_X + i * TRIAL_CELL, TRIAL_STRIP_Y, TRIAL_CELL, 48, code >> (TRIAL_CELLS - 1 - i) & 1 ? 235 : 16);
}
