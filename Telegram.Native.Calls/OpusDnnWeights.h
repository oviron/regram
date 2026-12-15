#pragma once

#include <fstream>
#include <memory>
#include <vector>

namespace winrt::Telegram::Native::Calls::implementation
{
    inline std::shared_ptr<const std::vector<uint8_t>> ReadOpusDnnWeights(hstring const& path)
    {
        if (path.empty())
        {
            return nullptr;
        }

        std::ifstream file(path.c_str(), std::ios::binary | std::ios::ate);
        if (!file)
        {
            return nullptr;
        }

        std::vector<uint8_t> weights(static_cast<size_t>(file.tellg()));
        file.seekg(0);

        if (!file.read(reinterpret_cast<char*>(weights.data()), weights.size()))
        {
            return nullptr;
        }

        return std::make_shared<const std::vector<uint8_t>>(std::move(weights));
    }
}
