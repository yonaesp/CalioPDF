
// ---- Calio PDF: se añade al final de src/api/capi.cpp al compilar ----
// Tesseract abre los idiomas por su ruta, y en Windows no puede si lleva acentos (C:\Users\José). Aquí los pide a la app, que se los da ya leídos.
#include <vector>
#include <allheaders.h>
typedef int (*CalioOcrReader)(const char *name, char *data, int size);
static CalioOcrReader calio_reader = nullptr;
static bool CalioOcrRead(const char *name, std::vector<char> *data) {
  int size = calio_reader(name, nullptr, 0);
  if (size <= 0) return false;
  data->reserve(size + 1);
  data->resize(size);
  return calio_reader(name, data->data(), size) == size;
}
extern "C" int CalioOcrInit(TessBaseAPI *handle, const char *languages, CalioOcrReader reader) {
  calio_reader = reader;
  // Sin TIFF, Leptonica se queja por la consola de una letra que solo usa para depurar.
  setMsgSeverity(L_SEVERITY_NONE);
  return handle->Init("", 0, languages, tesseract::OEM_LSTM_ONLY, nullptr, 0, nullptr, nullptr, false, CalioOcrRead);
}
