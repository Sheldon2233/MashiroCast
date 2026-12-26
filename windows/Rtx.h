// Both rendering processes own exactly one SDL renderer and presentation thread.
#pragma once
#ifdef MC_RTX_DLL
#define MC_RTX_API __declspec(dllexport)
#else
#define MC_RTX_API
#endif
// Negative means the actual rendering device is outside the supported target.
// Zero means D3D11 only. One requires driver readback, two means unconfirmed.
MC_RTX_API int mc_rtx_open(void *graphics);
MC_RTX_API int mc_rtx_next(void *graphics);
MC_RTX_API void mc_rtx_close(void);
MC_RTX_API unsigned mc_rtx_calls(void);
MC_RTX_API int mc_rtx_arch(void);
MC_RTX_API int mc_rtx_error(void);
